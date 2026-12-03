using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public sealed record LegacyCustomerIdentity(string SourceSystem,string CompanyCode,string CustomerCode);
public sealed record LegacySourceRowRef(string Worksheet,int Row,LegacyFinancialYear? Year);
public enum LegacySourceStatus { ReadyForDestinationMatching, ReviewRequired, Invalid, Blocked, Skipped }
public enum LegacyReviewField { SourceSelection, LegalName, BillingAddress, Contact, Gstin, Pan, TaxIdentity, HistoricalIdentity, CompatibleConsolidation }
public enum LegacyConflictKind { SourceSelection, UnorderableYear, NoValidRecord, InvalidLatestRecord, DifferentValues, IncoherentGroup,
    CrossYearIdentity, ConflictingTaxIdentity, ConsolidatedIdentityConflict, CompatibleConsolidation }
public enum LegacyResolutionKind { SelectRecord, SelectField, SelectCoherentGroup, AcceptCompatibleConsolidation, SelectOlderYear, Skip }
public sealed record LegacyConflictOption(LegacySourceRowRef Source,IReadOnlyList<string?> Values);
public sealed record LegacySourceConflict(string Id,string EvidenceFingerprint,LegacyCustomerIdentity Identity,
    LegacyFinancialYear? SelectedYear,LegacyReviewField Field,LegacyConflictKind Kind,
    IReadOnlyList<LegacyConflictOption> Options,IReadOnlyList<ImportDiagnostic> Diagnostics,bool RequiresResolution=true);
public sealed record LegacySourceResolution(LegacyCustomerIdentity Identity,string ConflictId,string EvidenceFingerprint,
    LegacyResolutionKind Kind,LegacySourceRowRef? Source=null,LegacyFinancialYear? Year=null,string? Reason=null);
public sealed record LegacyResolutionRejection(LegacySourceResolution Decision,string Code);
public sealed record LegacyGstinEvidence(LegacyCustomerIdentity Identity,LegacySourceRowRef Row);
public sealed record LegacySharedGstin(string Gstin,IReadOnlyList<LegacyCustomerIdentity> Identities,
    IReadOnlyList<LegacyGstinEvidence> Evidence,string EvidenceFingerprint);
public sealed record LegacyCustomerConsolidated(LegacyCustomerIdentity Identity,LegacyFinancialYear? SelectedYear,
    LegacyCustomerMasterCandidate? Master,IReadOnlyList<LegacySourceRowRef> SelectedRows,
    IReadOnlyList<LegacySourceRowRef> OlderRows,IReadOnlyList<LegacySourceRowRef> SourceRows,
    IReadOnlyList<LegacyCustomerSourceRow> SourceEvidence,
    IReadOnlyDictionary<string,LegacySourceRowRef> FieldSources,IReadOnlyList<ImportDiagnostic> Diagnostics,
    IReadOnlyList<LegacySourceConflict> Conflicts,IReadOnlyList<LegacySharedGstin> SharedGstinFindings,
    IReadOnlyList<LegacySourceResolution> AppliedResolutions,LegacySourceStatus Status,string Fingerprint)
{
    public bool UsesMultipleSourceRows=>FieldSources.Values.Distinct().Skip(1).Any();
}
public sealed record LegacySourceSummary(int SourceRows,int InvalidIdentityRows,int ValidIdentities,int RepeatedIdentities,
    int IdentityYearCombinations,int OlderYearRows,int LatestYearRows,int IdenticalLatestDuplicateRows,
    int CompatibleConsolidatedIdentities,int ReviewRequiredIdentities,int InvalidIdentities,int BlockedIdentities,
    int SkippedIdentities,int ReadyForMatchingIdentities,int CrossYearIdentityConflicts,int SharedGstinFindings);
public sealed record LegacySourcePreview(IReadOnlyList<LegacyCustomerConsolidated> Candidates,
    IReadOnlyList<LegacyCustomerSourceRow> InvalidIdentityRows,IReadOnlyList<LegacyResolutionRejection> RejectedResolutions,
    IReadOnlyList<ImportDiagnostic> Diagnostics,IReadOnlyList<LegacySharedGstin> SharedGstinFindings,LegacySourceSummary Summary,
    string SourceFileFingerprint);

/// <summary>Builds a source-only preview. Decisions are evidence references, not write authorization.</summary>
public static class LegacyCustomerConsolidation
{
    private const string RuleVersion="legacy-customer-consolidation-v1";
    private sealed record Evidence(LegacyCustomerSourceRow Row,IReadOnlyList<ImportDiagnostic> Diagnostics)
    {
        public LegacySourceRowRef Ref=>new(Row.Worksheet,Row.Row,Row.FinancialYear);
        public bool IsValid=>Row.FinancialYear is not null &&
            Diagnostics.All(d=>d.Severity!=ImportSeverity.Error) && Row.Master.LegalName is not null;
    }

    public static LegacySourcePreview Build(ImportSourceInfo source,string sourceSystem,
        LegacyCustomerNormalization input,IReadOnlyList<LegacySourceResolution>? resolutions=null,
        CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(source.Sha256.Length!=64 || !source.Sha256.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(sourceSystem))
            throw new ArgumentException("A source system and a SHA-256 source fingerprint are required.");
        var system=NormalizeId(sourceSystem);
        if(system.Length>64 || system.Any(ch=>!char.IsAsciiLetterUpper(ch) && !char.IsAsciiDigit(ch) && ch is not ('.' or '_' or '-')))
            throw new ArgumentException("Use a stable source-system identifier of up to 64 ASCII letters, digits, dots, underscores or hyphens.",
                nameof(sourceSystem));
        var decisions=(resolutions??[]).ToLookup(x=>x.Identity);
        var diagnosticsByRow=input.Diagnostics.ToLookup(d=>(d.Location.Worksheet,d.Location.Row));
        var invalid=new List<LegacyCustomerSourceRow>();
        var groups=new Dictionary<LegacyCustomerIdentity,List<Evidence>>();
        foreach(var row in input.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(row.LegacyCompanyCode) || string.IsNullOrWhiteSpace(row.Master.LegacyCode))
            {
                invalid.Add(row);
                continue;
            }
            var identity=new LegacyCustomerIdentity(system,NormalizeId(row.LegacyCompanyCode),NormalizeId(row.Master.LegacyCode));
            if(!groups.TryGetValue(identity,out var bucket)) groups.Add(identity,bucket=[]);
            bucket.Add(new(row,diagnosticsByRow[(row.Worksheet,row.Row)].OrderBy(d=>d.Location.Column)
                .ThenBy(d=>d.Code,StringComparer.Ordinal).ThenBy(d=>d.Severity).ToArray()));
        }

        var shared=FindShared(groups,cancellationToken);
        var sharedByIdentity=shared.SelectMany(f=>f.Identities.Select(id=>(id,f))).ToLookup(x=>x.id,x=>x.f);
        var rejected=new List<LegacyResolutionRejection>();
        foreach(var decision in resolutions??[])
            if(!groups.ContainsKey(decision.Identity)) rejected.Add(new(decision,"UnknownIdentity"));
        var candidates=new List<LegacyCustomerConsolidated>();
        int repeated=0,yearGroups=0,older=0,latest=0,identical=0,compatible=0,crossYear=0;
        foreach(var (identity,bucket) in groups.OrderBy(x=>x.Key.CompanyCode,StringComparer.Ordinal)
            .ThenBy(x=>x.Key.CustomerCode,StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows=bucket.OrderBy(x=>x.Ref.Worksheet,StringComparer.Ordinal).ThenBy(x=>x.Ref.Row).ToArray();
            if(rows.Select(r=>(r.Ref.Worksheet,r.Ref.Row)).Distinct().Count()!=rows.Length)
                throw new ArgumentException("Source row references must be unique within a legacy identity.");
            var dated=rows.Where(x=>x.Ref.Year is not null).GroupBy(x=>x.Ref.Year!.StartYear)
                .OrderByDescending(g=>g.Key).ToDictionary(g=>g.Key,g=>g.ToArray());
            var latestKey=dated.Count==0?(int?)null:dated.Keys.Max();
            var latestRows=latestKey is int key?dated[key]:[];
            repeated+=rows.Length>1?1:0;
            yearGroups+=dated.Count;
            older+=rows.Length-latestRows.Length-rows.Count(x=>x.Ref.Year is null);
            latest+=latestRows.Length;
            identical+=latestRows.Where(x=>x.IsValid).GroupBy(x=>MasterKey(x.Row.Master),StringComparer.Ordinal)
                .Sum(g=>g.Count()-1);

            var matchingShared=sharedByIdentity[identity].ToArray();
            var plan=new GroupPlan(source.Sha256.ToUpperInvariant(),identity,rows,dated,latestKey,
                matchingShared,decisions[identity].ToArray(),rejected,cancellationToken);
            var candidate=plan.Build();
            compatible+=plan.Compatible?1:0;
            crossYear+=HasCrossYearConflict(rows)?1:0;
            candidates.Add(candidate);
        }
        int Count(LegacySourceStatus status)=>candidates.Count(c=>c.Status==status);
        return new(candidates,invalid.OrderBy(r=>r.Worksheet,StringComparer.Ordinal).ThenBy(r=>r.Row).ToArray(),
            rejected,input.Diagnostics,shared,new(input.Rows.Count,invalid.Count,groups.Count,repeated,yearGroups,older,latest,identical,
                compatible,Count(LegacySourceStatus.ReviewRequired),Count(LegacySourceStatus.Invalid),Count(LegacySourceStatus.Blocked),
                Count(LegacySourceStatus.Skipped),Count(LegacySourceStatus.ReadyForDestinationMatching),crossYear,shared.Length),
            source.Sha256.ToUpperInvariant());
    }

    private sealed class GroupPlan(string file,LegacyCustomerIdentity identity,Evidence[] all,
        Dictionary<int,Evidence[]> byYear,int? latest,LegacySharedGstin[] shared,
        LegacySourceResolution[] decisions,List<LegacyResolutionRejection> rejected,CancellationToken token)
    {
        private readonly List<LegacySourceConflict> conflicts=[];
        private readonly List<LegacySourceResolution> accepted=[];
        private readonly HashSet<LegacySourceResolution> handled=[];
        private readonly Dictionary<string,LegacySourceRowRef> provenance=new(StringComparer.Ordinal);
        private readonly string groupHash=Hash(new {RuleVersion,file,identity,Rows=all.Select(r=>new
        {
            r.Ref,r.Row.Master,Original=r.Row.Original.OrderBy(c=>c.Key),r.Diagnostics
        }),Shared=shared.Select(s=>s.EvidenceFingerprint)});
        private bool unresolved;
        private bool combined;
        private bool conflictingGroup;
        private bool rejection;
        public bool Compatible {get;private set;}

        public LegacyCustomerConsolidated Build()
        {
            var year=latest;
            var rows=year is int newest?byYear[newest]:[];
            var selection=Add(LegacyReviewField.SourceSelection,all.Any(r=>r.Ref.Year is null)
                ?LegacyConflictKind.UnorderableYear:rows.Length==0?LegacyConflictKind.NoValidRecord:
                rows.Any(r=>!r.IsValid)?LegacyConflictKind.InvalidLatestRecord:LegacyConflictKind.SourceSelection,year,all,
                MasterValues,rows.Length==0 || all.Any(r=>r.Ref.Year is null) || rows.Any(r=>!r.IsValid));
            var selectionDecision=Decision(selection);
            if(selectionDecision is { } decision)
            {
                if(decision.Kind==LegacyResolutionKind.Skip && decision.Source is null && decision.Year is null)
                {
                    accepted.Add(decision);
                    return Finish(year,rows,null,LegacySourceStatus.Skipped);
                }
                var selected=decision.Source is null?null:all.SingleOrDefault(r=>r.Ref==decision.Source);
                if(decision.Kind==LegacyResolutionKind.SelectRecord && selected is {IsValid:true} &&
                    selected.Ref.Year!.StartYear==latest && decision.Year is null && ValidReason(decision))
                {
                    rows=[selected];
                    accepted.Add(decision);
                }
                else if(decision.Kind==LegacyResolutionKind.SelectOlderYear && decision.Source is null &&
                    decision.Year is { } older && older.StartYear<latest && byYear.TryGetValue(older.StartYear,out var olderRows) &&
                    olderRows.All(r=>r.IsValid) && ValidReason(decision))
                {
                    year=older.StartYear;
                    rows=olderRows;
                    accepted.Add(decision);
                }
                else Reject(decision,"InvalidSourceSelection");
            }
            var historical=all.Where(r=>r.Ref.Year is not null).ToArray();
            if(HasCrossYearConflict(historical))
            {
                var issue=Add(LegacyReviewField.HistoricalIdentity,LegacyConflictKind.CrossYearIdentity,year,historical,
                    m=>[m.LegalName,m.Gstin.Value,m.Pan.Value]);
                var answer=Decision(issue);
                if(answer is { Kind:LegacyResolutionKind.SelectRecord } && answer.Year is null && ValidReason(answer) &&
                    rows.SingleOrDefault(r=>r.Ref==answer.Source && r.IsValid) is { } evidence)
                {
                    rows=[evidence];
                    accepted.Add(answer);
                }
                else
                {
                    if(answer is not null) Reject(answer,"InvalidHistoricalIdentityDecision");
                    unresolved=true;
                }
            }
            if(selection.RequiresResolution && (selectionDecision is null || !accepted.Contains(selectionDecision)))
                return Finish(year,rows,null,rows.Length==0?LegacySourceStatus.Invalid:LegacySourceStatus.Blocked);
            if(rows.Length==0 || rows.Any(r=>!r.IsValid))
                return Finish(year,rows,null,LegacySourceStatus.Invalid);

            var name=Choose(LegacyReviewField.LegalName,year,rows,["LegalName"],m=>[m.LegalName])[0];
            var address=Choose(LegacyReviewField.BillingAddress,year,rows,
                ["BillingAddress","City","Pin","StateName","StateCode"],AddressValues);
            var contact=Choose(LegacyReviewField.Contact,year,rows,["Phone","Mobile"],m=>[m.Phone.Value,m.Mobile.Value]);
            var gst=Choose(LegacyReviewField.Gstin,year,rows,["Gstin"],m=>[m.Gstin.Value])[0];
            var pan=Choose(LegacyReviewField.Pan,year,rows,["Pan"],m=>[m.Pan.Value])[0];
            if(gst is not null && pan is not null && (gst.Length!=15 || !gst.Substring(2,10).Equals(pan,StringComparison.OrdinalIgnoreCase)))
            {
                var issue=Add(LegacyReviewField.TaxIdentity,LegacyConflictKind.ConflictingTaxIdentity,year,rows,m=>[m.Gstin.Value,m.Pan.Value]);
                var answer=Decision(issue);
                if(answer is {Kind:LegacyResolutionKind.SelectCoherentGroup,Year:null} && ValidReason(answer) &&
                    rows.SingleOrDefault(r=>r.Ref==answer.Source && (r.Row.Master.Gstin.Value is not null || r.Row.Master.Pan.Value is not null)) is { } tax)
                {
                    gst=tax.Row.Master.Gstin.Value;
                    pan=tax.Row.Master.Pan.Value;
                    provenance.Remove("Gstin");provenance.Remove("Pan");
                    if(gst is not null) provenance["Gstin"]=tax.Ref;
                    if(pan is not null) provenance["Pan"]=tax.Ref;
                    accepted.Add(answer);
                }
                else
                {
                    if(answer is not null) Reject(answer,"InvalidTaxIdentityDecision");
                    unresolved=true;
                }
            }
            var donors=provenance.Values.ToHashSet();
            var incompatible=rows.Where(r=>donors.Contains(r.Ref) &&
                (DifferentNonblank(r.Row.Master.LegalName,name) || DifferentNonblank(r.Row.Master.Gstin.Value,gst) ||
                 DifferentNonblank(r.Row.Master.Pan.Value,pan))).ToArray();
            if(incompatible.Length>0)
            {
                Add(LegacyReviewField.TaxIdentity,LegacyConflictKind.ConsolidatedIdentityConflict,year,rows,MasterValues);
                unresolved=true;
            }
            var master=unresolved?null:new LegacyCustomerMasterCandidate(identity.CustomerCode,name,address[0],
                new(address[1],address[2]),Candidate(contact[0]),Candidate(contact[1]),address[3],address[4],
                Candidate(gst),Candidate(pan));
            combined=master is not null && provenance.Values.Distinct().Skip(1).Any();
            Compatible=master is not null && rows.Length>1 && !conflictingGroup &&
                rows.Select(r=>MasterKey(r.Row.Master)).Distinct(StringComparer.Ordinal).Skip(1).Any();
            if(Compatible)
            {
                var compatible=Add(LegacyReviewField.CompatibleConsolidation,LegacyConflictKind.CompatibleConsolidation,
                    year,rows,MasterValues,false);
                var acknowledgment=Decision(compatible);
                if(acknowledgment is {Kind:LegacyResolutionKind.AcceptCompatibleConsolidation,Source:null,Year:null})
                    accepted.Add(acknowledgment);
                else if(acknowledgment is not null) Reject(acknowledgment,"InvalidConsolidationDecision");
            }
            return Finish(year,rows,master,unresolved?LegacySourceStatus.ReviewRequired:LegacySourceStatus.ReadyForDestinationMatching);
        }

        private string?[] Choose(LegacyReviewField field,int? year,Evidence[] rows,string[] keys,
            Func<LegacyCustomerMasterCandidate,string?[]> values)
        {
            token.ThrowIfCancellationRequested();
            var candidates=rows.Select(row=>(row,values:values(row.Row.Master))).ToArray();
            var union=new string?[keys.Length];
            var contradictory=false;
            for(var i=0;i<keys.Length;i++)
            {
                var variants=candidates.Select(c=>c.values[i]).Where(v=>v is not null)
                    .GroupBy(v=>Comparison(v,field==LegacyReviewField.Contact),StringComparer.Ordinal).ToArray();
                contradictory|=variants.Length>1;
                union[i]=variants.FirstOrDefault()?.Order(StringComparer.Ordinal).First();
            }
            // A compound value is accepted only when one source row supplies all its nonblank components.
            var chosen=contradictory?null:candidates.FirstOrDefault(c=>Equivalent(c.values,union,field==LegacyReviewField.Contact)).row;
            if(chosen is null)
            {
                conflictingGroup=true;
                if(field is LegacyReviewField.BillingAddress or LegacyReviewField.Contact)
                {
                    Add(field,contradictory?LegacyConflictKind.DifferentValues:LegacyConflictKind.IncoherentGroup,
                        year,rows,values,false);
                    return new string?[keys.Length];
                }
                var conflict=Add(field,contradictory?LegacyConflictKind.DifferentValues:LegacyConflictKind.IncoherentGroup,
                    year,rows,values);
                var decision=Decision(conflict);
                if(decision is not null && decision.Year is null && decision.Kind==
                    (keys.Length>1?LegacyResolutionKind.SelectCoherentGroup:LegacyResolutionKind.SelectField) &&
                    (field is LegacyReviewField.BillingAddress or LegacyReviewField.Contact || ValidReason(decision)) &&
                    candidates.SingleOrDefault(c=>c.row.Ref==decision.Source && c.values.Any(v=>v is not null)).row is { } match)
                {
                    chosen=match;
                    accepted.Add(decision);
                }
                else
                {
                    if(decision is not null) Reject(decision,"InvalidFieldDecision");
                    unresolved=true;
                    return new string?[keys.Length];
                }
            }
            var result=values(chosen.Row.Master);
            // Use source addressing only as a deterministic representation tie-breaker.
            for(var i=0;i<result.Length;i++) if(result[i] is not null) provenance[keys[i]]=chosen.Ref;
            return result;
        }

        private LegacySourceConflict Add(LegacyReviewField field,LegacyConflictKind kind,int? year,
            Evidence[] rows,Func<LegacyCustomerMasterCandidate,string?[]> values,bool requires=true)
        {
            token.ThrowIfCancellationRequested();
            var options=rows.Select(r=>new LegacyConflictOption(r.Ref,values(r.Row.Master))).ToArray();
            var diagnostics=rows.SelectMany(r=>r.Diagnostics).ToArray();
            var id=Hash(new {RuleVersion,file,identity,year,field,kind});
            var conflict=new LegacySourceConflict(id,Hash(new {id,groupHash,options,diagnostics}),identity,
                year is int y?new(y):null,field,kind,options,diagnostics,requires);
            conflicts.Add(conflict);
            return conflict;
        }

        private LegacySourceResolution? Decision(LegacySourceConflict conflict)
        {
            var matches=decisions.Where(d=>d.ConflictId==conflict.Id).ToArray();
            foreach(var item in matches) handled.Add(item);
            if(matches.Length==1 && StringComparer.Ordinal.Equals(matches[0].EvidenceFingerprint,conflict.EvidenceFingerprint))
                return matches[0];
            foreach(var item in matches) Reject(item,matches.Length>1?"DuplicateDecision":"StaleEvidence");
            return null;
        }

        private LegacyCustomerConsolidated Finish(int? year,Evidence[] selected,LegacyCustomerMasterCandidate? master,LegacySourceStatus status)
        {
            foreach(var decision in decisions.Where(d=>!handled.Contains(d))) Reject(decision,"UnknownOrStaleConflict");
            if(rejection && status==LegacySourceStatus.ReadyForDestinationMatching)
            {
                status=LegacySourceStatus.ReviewRequired;
                master=null;
                Compatible=false;
            }
            var refs=selected.Select(r=>r.Ref).ToArray();
            return new(identity,year is int y?new(y):null,master,refs,
                all.Where(r=>r.Ref.Year is { } known && known.StartYear<year).Select(r=>r.Ref).ToArray(),
                all.Select(r=>r.Ref).ToArray(),all.Select(r=>r.Row).ToArray(),
                master is null?new Dictionary<string,LegacySourceRowRef>():provenance,
                all.SelectMany(r=>r.Diagnostics).ToArray(),conflicts,shared,accepted,status,
                Hash(new {RuleVersion,groupHash,year,refs,master,Fields=provenance.OrderBy(p=>p.Key,StringComparer.Ordinal),
                    Conflicts=conflicts.Select(c=>c.EvidenceFingerprint),accepted,status,combined}));
        }

        private void Reject(LegacySourceResolution decision,string code)
        {
            rejection=true;
            rejected.Add(new(decision,code));
        }
    }

    private static LegacySharedGstin[] FindShared(Dictionary<LegacyCustomerIdentity,List<Evidence>> groups,CancellationToken token)
    {
        var index=new Dictionary<string,List<(LegacyCustomerIdentity Identity,LegacySourceRowRef Row)>>(StringComparer.Ordinal);
        foreach(var (id,rows) in groups)
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if(row.Row.Master.Gstin is not {State:ImportCandidateState.Candidate,Value:{ } gst}) continue;
            if(!index.TryGetValue(gst,out var matches)) index.Add(gst,matches=[]);
            matches.Add((id,row.Ref));
        }
        var shared=new List<LegacySharedGstin>();
        foreach(var (gstin,matches) in index.OrderBy(x=>x.Key,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var identities=matches.Select(v=>v.Identity).Distinct().OrderBy(id=>id.CompanyCode,StringComparer.Ordinal)
                .ThenBy(id=>id.CustomerCode,StringComparer.Ordinal).ToArray();
            if(identities.Length<2) continue;
            var evidence=matches.OrderBy(v=>v.Identity.CompanyCode,StringComparer.Ordinal)
                .ThenBy(v=>v.Identity.CustomerCode,StringComparer.Ordinal).ThenBy(v=>v.Row.Worksheet,StringComparer.Ordinal)
                .ThenBy(v=>v.Row.Row).Select(v=>new LegacyGstinEvidence(v.Identity,v.Row)).ToArray();
            shared.Add(new(gstin,identities,evidence,Hash(new{gstin,evidence})));
        }
        return shared.ToArray();
    }

    private static bool CrossYearDifference(Evidence[] rows,Func<LegacyCustomerMasterCandidate,string?> value)
    {
        return rows.Where(r=>r.Ref.Year is not null).Select(r=>Comparison(value(r.Row.Master)))
            .Where(x=>x is not null).Distinct(StringComparer.Ordinal).Skip(1).Any();
    }

    private static bool HasCrossYearConflict(Evidence[] rows)=>rows.Where(r=>r.Ref.Year is not null)
        .Select(r=>r.Ref.Year).Distinct().Skip(1).Any() &&
        (CrossYearDifference(rows,m=>m.Gstin.Value) || CrossYearDifference(rows,m=>m.Pan.Value) ||
         CrossYearDifference(rows,m=>m.LegalName));

    private static bool DifferentNonblank(string? left,string? right)=>left is not null && right is not null &&
        !StringComparer.Ordinal.Equals(Comparison(left),Comparison(right));
    private static string?[] AddressValues(LegacyCustomerMasterCandidate m)=>
        [m.BillingAddress,m.City.City,m.City.PossiblePin,m.StateName,m.StateCode];
    private static string?[] MasterValues(LegacyCustomerMasterCandidate m)=>
        [m.LegalName,..AddressValues(m),m.Phone.Value,m.Mobile.Value,m.Gstin.Value,m.Pan.Value];
    private static string MasterKey(LegacyCustomerMasterCandidate m)=>JsonSerializer.Serialize(
        MasterValues(m).Select((value,index)=>Comparison(value,index is 6 or 7)));
    private static bool Equivalent(string?[] lhs,string?[] rhs,bool phone)=>lhs.Select(x=>Comparison(x,phone))
        .SequenceEqual(rhs.Select(x=>Comparison(x,phone)),StringComparer.Ordinal);
    private static string NormalizeId(string value)=>value.Trim().ToUpperInvariant();
    private static string? Comparison(string? text,bool phone=false)=>text is null?null:
        phone?CustomerRules.NormalizePhone(text):Regex.Replace(text.Trim(),@"\s+"," ").ToUpperInvariant();
    private static ImportTextCandidate Candidate(string? value)=>new(value is null?ImportCandidateState.Blank:ImportCandidateState.Candidate,value);
    private static bool ValidReason(LegacySourceResolution decision)=>decision.Reason?.Trim() is {Length:>0 and <=500} reason &&
        !reason.Any(char.IsControl);
    private static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
