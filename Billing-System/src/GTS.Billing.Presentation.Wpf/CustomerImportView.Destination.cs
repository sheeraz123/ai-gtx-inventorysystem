using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView
{
    private async Task RefreshPreviewAsync()
    {
        if(matcher is null || source is null || source.RejectedResolutions.Count!=0 || parsed?.Source is not { } info ||
            Scope is not {Ready:true} scope) return;
        await RunAsync("Matching customers using the selected company’s current evidence…",async (ct,version)=>
        {
            preview=null;
            stage=3;
            var result=await matcher.PreviewAsync(new(scope.Company.CompanyId,info,source,destinationDecisions.ToArray()),ct);
            if(!Current(version,ct)) return;
            preview=result.Preview;
            stage=3;
            operation=null;
            if(preview is null)
            {
                selected.Clear();
                Say(result.MappingState==ImportMappingState.SchemaUnavailable?"Customer Import migration required.":
                    $"Destination preview unavailable ({result.Outcome}).");
                return;
            }
            var eligible=preview.Rows.Where(Eligible).Select(r=>r.Source.Identity).ToHashSet();
            foreach(var reviewed in sameYear.Keys.ToArray())
                if(!preview.Rows.Any(r=>r.Source.Identity==reviewed && r.RequiresSameYearSourceReview &&
                    r.EvidenceFingerprint==sameYear[reviewed].Evidence))
                    sameYear.Remove(reviewed);
            var removed=selected.RemoveWhere(id=>!eligible.Contains(id));
            if(preview.RejectedDecisions.Count>0)
                Say("Destination evidence changed or a decision was rejected. Review rejected decisions before approval.");
            else Say(removed==0?"Review the refreshed destination preview.":"Some selected identities are no longer eligible and were deselected.");
        });
    }

    private bool Eligible(ImportDestinationRow row)=>!completed.Contains(row.Source.Identity) &&
        row.Source.Master is not null && row.Source.SelectedYear is not null && row.Action switch
        {
            ImportProposalAction.Insert=>Scope?.Insert==true,
            ImportProposalAction.Update or ImportProposalAction.Unchanged=>Scope?.Update==true,
            _=>false
        };
    private string Selection(ImportDestinationRow row)=>completed.Contains(row.Source.Identity)?"Completed in this session":
        row.Action==ImportProposalAction.Skipped?(excluded.Contains(row.Source.Identity)?"Skipped by review / accounted for":"Skipped by review / awaiting exclusion"):
        selected.Contains(row.Source.Identity)?"Selected":excluded.Contains(row.Source.Identity)?"Excluded from this batch":
        CanUploadWithoutReview(row)?"Ready to upload":"Rejected";

    private void RenderDestination()
    {
        if(preview is null){body.Children.Add(Button("Refresh destination preview",RefreshPreviewAsync));return;}
        var summary=preview.Summary;
        body.Children.Add(Row(Card("Insert",summary.Inserts),Card("Update",summary.Updates),Card("Unchanged",summary.Unchanged),
            Card("Rejected",preview.Rows.Count(r=>!completed.Contains(r.Source.Identity) &&
                r.Action!=ImportProposalAction.Skipped && !CanUploadWithoutReview(r))),Card("Skipped",summary.Skipped)));
        var reasonFilter=RenderReasons(preview.Rows.SelectMany(r=>CustomerImportReview.Destination(r)
            .Select(reason=>(r.Source.Identity,reason))),preview.Rows.Count,destinationReason);
        body.Children.Add(Label($"{selected.Count} selected of {BatchLimit} allowed  •  {excluded.Count} excluded  •  "+
            $"{invalidExcluded.Count}/{preview.InvalidIdentityRows.Count} invalid rows excluded  •  {completed.Count} completed in this session"));
        var query=Input(destinationQuery);
        var filter=Choices(new object[]{"All actions"}.Concat(Enum.GetValues<ImportProposalAction>().Cast<object>()));
        filter.SelectedItem=(object?)destinationFilter??"All actions";
        body.Children.Add(Row(Label("Search legacy customer code"),query,filter,reasonFilter,Button("Apply filter",()=>
        {
            destinationQuery=query.Text.Trim(); destinationFilter=filter.SelectedItem as ImportProposalAction?;
            destinationReason=(reasonFilter.SelectedItem as Choice<string?>)?.Value;
            destinationPage=1;Render();
        }),Button("Refresh",RefreshPreviewAsync)));
        var page=preview.Filter(new(destinationQuery,destinationFilter,Page:destinationPage,PageSize:PageSize,ReasonCode:destinationReason));
        var rows=page.Rows.Select(r=>new {Row=r,State=Selection(r),Changed=r.Changes.Count(c=>c.Existing!=c.Proposed),
            Match=r.MatchMethod??"—",Outcome=CanUploadWithoutReview(r) || completed.Contains(r.Source.Identity) ||
                r.Action==ImportProposalAction.Skipped?r.Action.ToString():"Rejected"}).ToArray();
        var grid=Table(rows,("Selection","State"),("Legacy code","Row.Source.Identity.CustomerCode"),("Name","Row.Source.Master.LegalName"),
            ("Year","Row.Source.SelectedYear.StartYear"),("GTS code","Row.CustomerCode"),("Proposal","Outcome"),
            ("Match evidence","Match"),("Changed fields","Changed"));
        body.Children.Add(grid);
        grid.SelectionMode=DataGridSelectionMode.Extended;
        ImportDestinationRow? SelectedRow()=>rows.FirstOrDefault(r=>ReferenceEquals(r,grid.SelectedItem))?.Row;
        body.Children.Add(Pager(destinationPage,page.Total,next=>{destinationPage=next;Render();}));
        body.Children.Add(Button("View record details",()=>
        {
            if(SelectedRow() is { } row) ReviewDestination(row);
        }));
        if(preview.RejectedDecisions.Count>0 && Scope?.Resolve==true)
            body.Children.Add(Button("Remove rejected destination decisions",()=>
            {
                var rejected=preview.RejectedDecisions.ToHashSet();
                destinationDecisions.RemoveAll(rejected.Contains);
                return RefreshPreviewAsync();
            }));
        var upload=Button("Continue to final approval",PrepareUploadBatch);
        upload.IsEnabled=preview.MappingPersistenceAvailable && preview.RejectedDecisions.Count==0 &&
            preview.Rows.Any(CanUploadWithoutReview);
        body.Children.Add(Label("Ready records will be uploaded after final approval. Open record details to see why a record was rejected."));
        footer.Children.Add(Row(upload));
    }

    private void PrepareUploadBatch()
    {
        if(preview is not {MappingPersistenceAvailable:true,RejectedDecisions.Count:0} current ||
            !current.Rows.Any(CanUploadWithoutReview))
        {
            Say("No records are ready to upload. Check the upload diagnostics.");
            Render();
            return;
        }
        selected.Clear();
        excluded.Clear();
        invalidExcluded.Clear();
        foreach(var row in current.Rows.Where(CanUploadWithoutReview).Take(BatchLimit))
            selected.Add(row.Source.Identity);
        foreach(var row in current.Rows.Where(r=>!selected.Contains(r.Source.Identity) && !completed.Contains(r.Source.Identity)))
            excluded.Add(row.Source.Identity);
        invalidExcluded.UnionWith(current.InvalidIdentityRows.Select(Reference));
        if(ApprovalReady())
        {
            operation=Guid.NewGuid();
            stage=4;
            Say("Approve the upload to save all eligible customers to Customer Master.");
        }
        else Say("No batch can be submitted from this preview. Check the upload diagnostics.");
        Render();
    }

    private bool CanUploadWithoutReview(ImportDestinationRow row)=>
        Eligible(row) && (!row.RequiresSameYearSourceReview || sameYear.ContainsKey(row.Source.Identity));

    private bool ApprovalReady()=>preview is {MappingPersistenceAvailable:true,RejectedDecisions.Count:0} p &&
        (Scope?.Resolve==true || mapping.Count+sourceDecisions.Count+destinationDecisions.Count+sameYear.Count==0) &&
        selected.Count is >0 and <=BatchLimit && p.Rows.Count(r=>selected.Contains(r.Source.Identity) && Eligible(r) &&
            (!r.RequiresSameYearSourceReview || sameYear.ContainsKey(r.Source.Identity)))==selected.Count &&
        p.Rows.All(r=>selected.Contains(r.Source.Identity) || excluded.Contains(r.Source.Identity) || completed.Contains(r.Source.Identity)) &&
        p.InvalidIdentityRows.All(r=>invalidExcluded.Contains(Reference(r)));

    private static LegacySourceRowRef Reference(LegacyCustomerSourceRow row)=>new(row.Worksheet,row.Row,row.FinancialYear);

    private void InspectInvalid(bool exclusions)
    {
        var rows=source?.InvalidIdentityRows??[];
        var panel=new StackPanel();
        panel.Children.Add(Label($"{rows.Count} source rows lack a valid legacy identity. Excluded rows remain visible in committed outcome history."));
        var page=1;
        var items=new StackPanel();
        var diagnostics=(normalized?.Diagnostics??[]).ToLookup(d=>(d.Location.Worksheet,d.Location.Row));
        panel.Children.Add(items);
        void Draw()
        {
            items.Children.Clear();
            var visible=rows.Skip((page-1)*PageSize).Take(PageSize).Select(r=>new {r.Worksheet,r.Row,Reference=Reference(r),
                Reason=string.Join(", ",diagnostics[(r.Worksheet,r.Row)].Select(d=>d.Code).Distinct().Take(10)),
                State=invalidExcluded.Contains(Reference(r))?"Excluded":"Awaiting exclusion"});
            var displayed=visible.ToArray();
            var grid=Table(displayed,("Worksheet","Worksheet"),("Row","Row"),("Diagnostics","Reason"),("State","State"));
            items.Children.Add(grid);
            if(exclusions) items.Children.Add(Row(Button("Exclude selected invalid row",()=>
            {
                var row=displayed.FirstOrDefault(x=>ReferenceEquals(x,grid.SelectedItem));
                if(row is not null){invalidExcluded.Add(row.Reference);Draw();}
            })));
            items.Children.Add(Pager(page,rows.Count,next=>{page=next;Draw();}));
        }
        Draw();
        if(exclusions) panel.Children.Add(Row(Button($"Exclude all {rows.Count} invalid rows",()=>
        {
            if(!Confirm($"Explicitly exclude all {rows.Count} invalid source rows from this atomic batch?")) return;
            invalidExcluded.UnionWith(rows.Select(Reference));Draw();
        })));
        ReviewWindow("Invalid source rows",panel).ShowDialog();
        Render();
    }

    private void ReviewDestination(ImportDestinationRow row)
    {
        var scope=Scope!;
        var panel=new StackPanel();
        var applied=row.AcceptedDecisions.Where(d=>d.Kind is ImportDestinationDecisionKind.AcceptField or
            ImportDestinationDecisionKind.PreserveField).Select(d=>d.ConflictId).ToHashSet();
        panel.Children.Add(Label($"{scope.Company.Name}  •  {row.Source.Identity.CustomerCode}  •  {row.Action}  •  {row.CustomerCode}"));
        panel.Children.Add(Table(row.Changes.Select(c=>new {Change=c,
            Incoming=c.Validation=="Blank source preserves destination"?"Blank":c.Incoming??c.Proposed,
            Accepted=c.ReviewRequired?"Pending review":c.Proposed??c.Existing,
            Origin=c.Source is null?"—":$"{c.Source.Worksheet} / row {c.Source.Row}",
            Review=c.ReviewRequired?"Required":c.Validation}),
            ("Field","Change.Field"),("Existing","Change.Existing"),("Incoming value","Incoming"),
            ("Accepted","Accepted"),("Source","Origin"),("Baseline comparison","Change.Comparison"),("Review","Review")));
        if(row.Source.SourceEvidence.Count>0) panel.Children.Add(Button("View source evidence",()=>InspectSourceRows(row.Source.SourceEvidence)));
        if(applied.Count>0) panel.Children.Add(Label($"{applied.Count} field decisions accepted by destination matching."));
        if(row.MatchOptions.Count>0)
            panel.Children.Add(Table(row.MatchOptions,("Candidate code","Code"),("Name","LegalName"),("Status","Status")));
        if(row.RequiresSameYearSourceReview)
        {
            var reason=Choices(new[]{"CorrectedSourceRecord","ConfirmedSameYearRevision"});
            reason.SelectedItem=sameYear.GetValueOrDefault(row.Source.Identity).Reason;
            var save=Button("Record same-year review",()=>
            {
                if(reason.SelectedItem is string selectedReason)
                {
                    sameYear[row.Source.Identity]=(selectedReason,row.EvidenceFingerprint);
                    Say("Same-year source review recorded.");
                }
            });
            save.IsEnabled=scope.Resolve;
            panel.Children.Add(Row(Label("Same-year source revision requires review"),reason,save));
        }

        var window=ReviewWindow("Destination field comparison",panel);
        var options=row.Conflicts.Select(x=>new Choice<ImportDestinationConflict>(x,$"{x.Scope} — {x.Message}")).ToArray();
        var conflict=Choices(options);
        panel.Children.Add(Row(Label("Destination review"),conflict));
        var decisionPanel=new StackPanel();
        panel.Children.Add(decisionPanel);
        conflict.SelectionChanged+=(_,_) =>
        {
            decisionPanel.Children.Clear();
            if(conflict.SelectedItem is not Choice<ImportDestinationConflict> selectedConflict) return;
            var item=selectedConflict.Value;
            decisionPanel.Children.Add(Label(item.Message));
            if(item.ValidationFields is {Count:>0}) decisionPanel.Children.Add(Label("Customer Master fields · "+string.Join(", ",item.ValidationFields)));
            var kinds=DestinationActions(item);
            if(!scope.Resolve || kinds.Length==0 || completed.Contains(row.Source.Identity)) return;
            var choice=Choices(item.Choices.Select(id=>
            {
                var match=row.MatchOptions.FirstOrDefault(x=>x.CustomerId==id);
                var label=item.ChoiceLabels?.GetValueOrDefault(id) ??
                    (match is null?id.ToString("D"):$"{match.Code} — {match.LegalName} ({match.Status})");
                return new Choice<Guid>(id,label);
            }));
            var action=Choices(kinds);
            action.SelectedIndex=0;
            if(item.Choices.Count==1) choice.SelectedIndex=0;
            var gst=Choices(new[]{"Regular","Composition","SezUnit","SezDeveloper","GovernmentSpecial"});
            var reason=Input("",500,240);
            decisionPanel.Children.Add(Row(action));
            if(item.Choices.Count>0) decisionPanel.Children.Add(Row(Label("Eligible choice"),choice));
            if(kinds.Contains(ImportDestinationDecisionKind.ConfirmRegistrationType))
                decisionPanel.Children.Add(Row(Label("Registration type"),gst));
            decisionPanel.Children.Add(Row(Label("Reason"),reason,Button("Apply decision",async ()=>
            {
                if(action.SelectedItem is not ImportDestinationDecisionKind kind || string.IsNullOrWhiteSpace(reason.Text)) return;
                var id=(choice.SelectedItem as Choice<Guid>)?.Value;
                if(kind is ImportDestinationDecisionKind.SelectCustomer or ImportDestinationDecisionKind.SelectBillingAddress or
                    ImportDestinationDecisionKind.SelectContact && id is null) return;
                if(kind==ImportDestinationDecisionKind.ConfirmRegistrationType && gst.SelectedItem is null) return;
                var customer=kind switch
                {
                    ImportDestinationDecisionKind.SelectCustomer=>id,
                    ImportDestinationDecisionKind.ConfirmRegistrationType or ImportDestinationDecisionKind.Skip=>null,
                    _=>row.CustomerId
                };
                Guid? child=kind is ImportDestinationDecisionKind.SelectBillingAddress or ImportDestinationDecisionKind.SelectContact ||
                    item.Issue==ImportDestinationIssue.FieldChange?id:null;
                var decision=new ImportDestinationDecision(scope.Company.CompanyId,parsed!.Source!.Sha256,row.Source.Fingerprint,
                    row.EvidenceFingerprint,item.Id,kind,customer,child,reason.Text.Trim(),
                    kind==ImportDestinationDecisionKind.ConfirmRegistrationType?gst.SelectedItem as string:null);
                if(kind==ImportDestinationDecisionKind.Skip)
                    destinationDecisions.RemoveAll(x=>x.CandidateFingerprint==row.Source.Fingerprint);
                Replace(destinationDecisions,decision,x=>x.ConflictId==item.Id && x.CandidateFingerprint==row.Source.Fingerprint);
                selected.Remove(row.Source.Identity);
                sameYear.Remove(row.Source.Identity);
                window.Close();
                await RefreshPreviewAsync();
            })));
        };
        if(options.Length>0) conflict.SelectedIndex=0;
        window.ShowDialog();
        Render();
    }

    private static ImportDestinationDecisionKind[] DestinationActions(ImportDestinationConflict issue)=>issue.Scope switch
    {
        "Skip identity"=>[ImportDestinationDecisionKind.Skip],
        "Customer match" when issue.Choices.Count>0=>[ImportDestinationDecisionKind.SelectCustomer],
        "Accept or reject match"=>[ImportDestinationDecisionKind.RejectMatch],
        "GST registration" when issue.ReasonCode==CustomerImportReview.Registration =>
            [ImportDestinationDecisionKind.ConfirmRegistrationType],
        "Alternate telephone"=>[ImportDestinationDecisionKind.PreserveField],
        _=>issue.Issue switch
        {
            ImportDestinationIssue.FieldChange=>[ImportDestinationDecisionKind.AcceptField,ImportDestinationDecisionKind.PreserveField],
            ImportDestinationIssue.BillingAddress when issue.Choices.Count>0=>[ImportDestinationDecisionKind.SelectBillingAddress],
            ImportDestinationIssue.Contact when issue.Choices.Count>0=>[ImportDestinationDecisionKind.SelectContact],
            ImportDestinationIssue.AmbiguousGstin or ImportDestinationIssue.SecondaryEvidence when issue.Choices.Count>0=>
                [ImportDestinationDecisionKind.SelectCustomer],
            _=>[]
        }
    };
}
