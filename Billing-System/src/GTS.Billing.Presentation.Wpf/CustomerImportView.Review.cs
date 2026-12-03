using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView
{
    private string? sourceReason,destinationReason;
    private readonly Dictionary<LegacyCustomerIdentity,ImportDestinationDecision> telephoneReview=[];

    private ComboBox RenderReasons(IEnumerable<(LegacyCustomerIdentity Identity,ImportReviewReason Reason)> evidence,
        int overall,string? selectedReason)
    {
        var counts=CustomerImportReview.Count(evidence);
        var catalog=new Expander {Header=$"Bulk Review Center · {overall:N0} identities · review reasons overlap",
            Content=Table(counts,("Category","Reason.Kind"),("Reason","Reason.Label"),("Code","Reason.Code"),
                ("Identities","Identities"),("Occurrences","Occurrences"))};
        body.Children.Add(catalog);
        var options=new[]{new Choice<string?>((string?)null,"All reasons")}.Concat(
            counts.GroupBy(r=>r.Reason.Code).Select(g=>new Choice<string?>(g.Key,g.First().Reason.Label))).ToArray();
        var filter=Choices(options,210);
        filter.SelectedItem=options.FirstOrDefault(x=>x.Value==selectedReason)??options[0];
        return filter;
    }

    private void RenderDestinationReasons(ImportDestinationPreview current)
    {
        var rows=current.Rows;
        var decisions=rows.Where(r=>r.Action==ImportProposalAction.ReviewRequired).Select(r=>
            CustomerImportReview.Destination(r).Where(x=>x.Kind==ImportReviewKind.Decision).ToArray()).ToArray();
        int Only(string code)=>decisions.Count(x=>x.Length==1 && x[0].Code==code);
        var both=decisions.Count(x=>x.Length==2 && x.Any(r=>r.Code==CustomerImportReview.Registration) &&
            x.Any(r=>r.Code==CustomerImportReview.Telephone));
        var multi=rows.Count(r=>CustomerImportReview.Destination(r).Select(x=>x.Code).Distinct().Skip(1).Any());
        body.Children.Add(Label($"GST only {Only(CustomerImportReview.Registration):N0} · Telephone only {Only(CustomerImportReview.Telephone):N0} · Both only {both:N0} · "+
            $"One actionable requirement {decisions.Count(x=>x.Length==1):N0} · Other or additional review reasons {decisions.Length-Only(CustomerImportReview.Registration)-Only(CustomerImportReview.Telephone)-both:N0} · Multiple reason codes {multi:N0}"));
        body.Children.Add(Label($"Persistent mapping {rows.Count(r=>r.MappingState==ImportMappingState.Found):N0} · "+
            $"Exact GSTIN candidates {rows.Count(r=>r.ExactGstinCandidates>0):N0} · Exact code candidates {rows.Count(r=>r.ExactCodeCandidates>0):N0} · "+
            $"Ambiguous GSTIN or contradictory evidence {current.Summary.AmbiguousMatches:N0} · Many-to-one {current.Summary.ManyToOne:N0} · "+
            $"Code collisions {rows.Count(r=>r.Conflicts.Any(c=>c.Issue==ImportDestinationIssue.CodeCollision)):N0} · "+
            $"Existing customer under review {rows.Count(r=>r.CustomerId.HasValue && r.Action==ImportProposalAction.ReviewRequired):N0} · "+
            $"Unmatched insert proposals {current.Summary.Inserts:N0}"));
    }

    private static ImportDestinationConflict? GroupedIssue(ImportDestinationRow row,ImportDestinationDecisionKind action) =>
        action==ImportDestinationDecisionKind.Skip
            ?row.Action==ImportProposalAction.ReviewRequired
                ?row.Conflicts.SingleOrDefault(c=>c.Scope=="Skip identity" && !c.RequiresResolution)
                :null
            :CustomerImportReview.TelephoneChoice(row);

    private void RenderGroupedReview(Func<ImportDestinationRow[]> selectedRows)
    {
        if(Scope is not {Ready:true,Resolve:true} scope || parsed?.Source is not { } info) return;
        var queuedAction=telephoneReview.Values.FirstOrDefault()?.Kind;
        body.Children.Add(Label($"Grouped review · {telephoneReview.Count:N0} queued across all pages"+
            (queuedAction is {} action?$" · {GroupedActionLabel(action)}":"")+
            " · Use Ctrl or Shift to highlight multiple rows."));
        void Queue(ImportDestinationDecisionKind kind)
        {
            if(queuedAction is {} prior && prior!=kind)
            {Say("Finish or clear the current group before queueing a different action.");return;}
            var rows=selectedRows().Select(r=>(Row:r,Issue:GroupedIssue(r,kind))).ToArray();
            if(rows.Length==0 || rows.Any(x=>x.Issue is null || completed.Contains(x.Row.Source.Identity)))
            {Say("Highlight records that all support this action. No records were added to the queue.");return;}
            foreach(var (row,issue) in rows)
                telephoneReview[row.Source.Identity]=new(scope.Company.CompanyId,info.Sha256,row.Source.Fingerprint,
                    row.EvidenceFingerprint,issue!.Id,kind);
            Render();
        }
        var queueSkip=Button("Queue highlighted for skip",()=>Queue(ImportDestinationDecisionKind.Skip));
        var queueTelephone=Button("Queue highlighted for telephone omission",()=>Queue(ImportDestinationDecisionKind.PreserveField));
        queueTelephone.Visibility=scope.Insert?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        body.Children.Add(Row(queueSkip,queueTelephone,Button("Remove highlighted",()=>
        {
            foreach(var row in selectedRows()) telephoneReview.Remove(row.Source.Identity);
            Render();
        }),Button("Clear queue",()=>{telephoneReview.Clear();Render();}),
            Button("Review queued records",ReviewTelephoneQueue)));
    }

    private static string GroupedActionLabel(ImportDestinationDecisionKind kind)=>
        kind==ImportDestinationDecisionKind.Skip?"Skip in preview":"Omit alternate telephone";

    private void ReviewTelephoneQueue()
    {
        if(telephoneReview.Count==0){Say("Queue at least one eligible identity for grouped review.");return;}
        var kind=telephoneReview.Values.First().Kind;
        var panel=new StackPanel();
        panel.Children.Add(Label(kind==ImportDestinationDecisionKind.Skip
            ?"These identities will be skipped in this import preview. Existing customer records are preserved."
            :"The selected legacy alternate telephone values will not be imported because no supported contact identity is available. Original source evidence is retained."));
        panel.Children.Add(Label($"{telephoneReview.Count:N0} identities queued. This decision does not select an execution batch."));
        var records=Table(telephoneReview.Keys.OrderBy(x=>x.CompanyCode).ThenBy(x=>x.CustomerCode).ToArray(),
            ("Legacy company","CompanyCode"),("Legacy customer","CustomerCode"));
        panel.Children.Add(records);
        var reason=Input("",500,300);
        var dialog=ReviewWindow(GroupedActionLabel(kind),panel);
        panel.Children.Add(Row(Button("Remove highlighted identity",()=>
        {
            if(records.SelectedItem is LegacyCustomerIdentity id) telephoneReview.Remove(id);
            dialog.Close();Render();
        })));
        panel.Children.Add(Row(Label("Shared reason"),reason,Button("Apply shared reason",async ()=>
        {
            var explanation=reason.Text.Trim();
            if(explanation.Length==0 || !Confirm($"{GroupedActionLabel(kind)} for {telephoneReview.Count:N0} queued identities?")) return;
            dialog.Close();
            await ApplyTelephoneReviewAsync(explanation);
        })));
        dialog.ShowDialog();
    }

    private async Task ApplyTelephoneReviewAsync(string reason)
    {
        if(matcher is null || source is null || parsed?.Source is not { } info || preview is not { } baseline ||
            Scope is not {Ready:true,Resolve:true} scope || telephoneReview.Count==0) return;
        var queued=telephoneReview.ToArray();
        var kind=queued[0].Value.Kind;
        if(kind!=ImportDestinationDecisionKind.Skip && !scope.Insert) return;
        var rows=baseline.Rows.ToDictionary(r=>r.Source.Identity);
        if(queued.Any(entry=>!rows.TryGetValue(entry.Key,out var row) || completed.Contains(entry.Key) ||
            entry.Value.Kind!=kind || GroupedIssue(row,kind)?.Id!=entry.Value.ConflictId || row.EvidenceFingerprint!=entry.Value.EvidenceFingerprint ||
            row.Source.Fingerprint!=entry.Value.CandidateFingerprint ||
            entry.Value.CompanyId!=scope.Company.CompanyId || entry.Value.SourceFileFingerprint!=info.Sha256))
        {Say("The queued evidence is stale. Clear or remove affected identities and review the current preview.");return;}
        var additions=queued.Select(x=>x.Value with {Reason=reason}).ToArray();
        var proposed=destinationDecisions.Concat(additions).ToArray();
        await RunAsync("Revalidating every queued identity…",async (ct,version)=>
        {
            var result=await matcher.PreviewAsync(new(scope.Company.CompanyId,info,source,proposed),ct);
            if(!Current(version,ct)) return;
            if(result.Preview is not {MappingPersistenceAvailable:true,RejectedDecisions.Count:0} verified ||
                !additions.All(verified.Rows.SelectMany(r=>r.AcceptedDecisions).ToHashSet().Contains) ||
                queued.Any(x=>!verified.Rows.Any(r=>r.Source.Identity==x.Key &&
                    (kind==ImportDestinationDecisionKind.Skip?r.Action==ImportProposalAction.Skipped:
                        r.CustomerId is null && r.Action is ImportProposalAction.Insert or ImportProposalAction.ReviewRequired))))
            {
                preview=null;
                operation=null;
                telephoneReview.Clear();
                Say("Grouped review rejected in full. Refresh the preview and review the current evidence.");
                return;
            }
            destinationDecisions.AddRange(additions);
            preview=verified;
            telephoneReview.Clear();
            operation=null;
            destinationPage=1;
            // No decisions may implicitly select an execution identity.
            selected.RemoveWhere(id=>!verified.Rows.Any(r=>r.Source.Identity==id && Eligible(r)));
            Say($"{additions.Length:N0} grouped decisions accepted in this preview.");
        });
    }
}
