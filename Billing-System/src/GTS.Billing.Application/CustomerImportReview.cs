namespace GTS.Billing.Application;

public enum ImportReviewKind { Information, Decision, Blocker }
public sealed record ImportReviewReason(string Code,string Label,ImportReviewKind Kind);
public sealed record ImportReviewCount(ImportReviewReason Reason,int Identities,int Occurrences);
public static class CustomerImportReview
{
    public const string Registration="GST_REGISTRATION";
    public const string Telephone="TELEPHONE_OMISSION";

    public static IEnumerable<ImportReviewReason> Source(LegacyCustomerConsolidated row)
    {
        foreach(var conflict in row.Conflicts.Where(c=>c.RequiresResolution && !row.AppliedResolutions.Any(d=>d.ConflictId==c.Id)))
            yield return new($"SOURCE_{conflict.Kind}_{conflict.Field}",$"{conflict.Kind} · {conflict.Field}",
                row.Status==LegacySourceStatus.Blocked ? ImportReviewKind.Blocker : ImportReviewKind.Decision);
        foreach(var diagnostic in row.Diagnostics.Where(d=>d.Severity==ImportSeverity.Error))
            yield return new($"SOURCE_DIAGNOSTIC_{diagnostic.Code}",diagnostic.Code,
                row.Status==LegacySourceStatus.Blocked || row.Status==LegacySourceStatus.Invalid ? ImportReviewKind.Blocker : ImportReviewKind.Information);
        if(row.SharedGstinFindings.Count>0)
            yield return new("SOURCE_SHARED_GSTIN","Shared source GSTIN",ImportReviewKind.Information);
    }

    public static IEnumerable<ImportReviewReason> Destination(ImportDestinationRow row)
    {
        foreach(var reason in Source(row.Source)) yield return reason;
        foreach(var conflict in row.Conflicts.Where(c=>c.RequiresResolution && !row.AcceptedDecisions.Any(d=>d.ConflictId==c.Id)))
            yield return new(conflict.ReasonCode??$"DESTINATION_{conflict.Issue}",conflict.ReasonCode switch
            {
                Registration=>"GST registration classification",
                Telephone=>"Alternate telephone omission",
                _=>conflict.Issue.ToString()
            }, row.Action is ImportProposalAction.Invalid or ImportProposalAction.Blocked
                ? ImportReviewKind.Blocker : ImportReviewKind.Decision);
        if(row.RequiresSameYearSourceReview)
            yield return new("SAME_YEAR_REVISION","Same-year revision review",ImportReviewKind.Decision);
    }

    public static IReadOnlyList<ImportReviewCount> Count(IEnumerable<(LegacyCustomerIdentity Identity,ImportReviewReason Reason)> evidence) =>
        evidence.GroupBy(x=>x.Reason).Select(g=>new ImportReviewCount(g.Key,g.Select(x=>x.Identity).Distinct().Count(),g.Count()))
            .OrderBy(x=>x.Reason.Kind).ThenByDescending(x=>x.Identities).ThenBy(x=>x.Reason.Code,StringComparer.Ordinal).ToArray();

    // This is the insert-only omission branch. Existing customer contacts are outside grouped review.
    public static ImportDestinationConflict? TelephoneChoice(ImportDestinationRow row) =>
        row is {Action:ImportProposalAction.ReviewRequired,CustomerId:null,ContactId:null} &&
        row.Source.Status==LegacySourceStatus.ReadyForDestinationMatching &&
        row.Source.Master?.Phone.Value is {Length:>0}
            ?row.Conflicts.SingleOrDefault(c=>c.RequiresResolution && c.ReasonCode==Telephone)
            :null;
}
