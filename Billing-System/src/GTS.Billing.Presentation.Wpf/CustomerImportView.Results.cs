using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView
{
    private CustomerImportHistoryResult? historyResult;
    private bool approved;

    private void RenderApproval()
    {
        if(!ApprovalReady() || operation is null || preview is null)
        {
            body.Children.Add(Label("Approval is unavailable. Return to destination review."));
            return;
        }
        var rows=preview.Rows.Where(CanUploadWithoutReview).ToArray();
        body.Children.Add(Label($"{Scope!.Company.Name} ({Scope.Company.Code})\nSource system {sourceSystem}  •  {parsed!.Source!.FileName}  •  {worksheet}\n"+
            $"Source SHA-256 {parsed.Source.Sha256}\nApproved projection {preview.Fingerprint}\nOperation ID {operation:D}"));
        body.Children.Add(Row(Card("Ready to import",rows.Length),Card("Insert",rows.Count(r=>r.Action==ImportProposalAction.Insert)),
            Card("Update",rows.Count(r=>r.Action==ImportProposalAction.Update)),Card("Unchanged",rows.Count(r=>r.Action==ImportProposalAction.Unchanged)),
            Card("Excluded",preview.Rows.Count-completed.Count-rows.Length),Card("Previously completed",completed.Count),Card("Invalid rows excluded",invalidExcluded.Count)));
        body.Children.Add(Label($"The upload processes all ready records in batches of up to {BatchLimit}. "+
            $"{preview.Summary.ReviewRequired} review-required identities exist in the whole preview. "+
            "Unchanged rows can record identity mapping or accepted field baselines."));
        body.Children.Add(Label("Each new customer receives one mandatory zero-value unposted opening-balance draft. Legacy financial amounts, opening balances, ledger postings and inventory movements are outside this import."));
        body.Children.Add(Table(rows,("Legacy company","Source.Identity.CompanyCode"),("Legacy customer","Source.Identity.CustomerCode"),
            ("Customer name","Source.Master.LegalName"),("Proposed action","Action")));
        approved=false;
        var submit=Button("Import all approved records",SubmitAsync);
        submit.IsEnabled=false;
        submit.SetResourceReference(StyleProperty,"PrimaryBillingButton");
        var confirm=new CheckBox {Content="I approve all ready records shown for this destination."};
        confirm.Checked+=(_,_)=>submit.IsEnabled=approved=true;
        confirm.Unchecked+=(_,_)=>submit.IsEnabled=approved=false;
        body.Children.Add(confirm);
        footer.Children.Add(Row(submit));
    }

    private async Task SubmitAsync()
    {
        if(busy || uncertain || !approved || !ApprovalReady() || operation is not Guid id ||
            Scope is not {Ready:true} scope || executor is null || path is null) return;
        if(matcher is null || source is null || parsed?.Source is not { } info || preview is not { } initial) return;
        var approvedRows=initial.Rows.Where(CanUploadWithoutReview).ToDictionary(row=>row.Source.Identity);
        var batchPreview=initial;
        var sourcePath=path;
        await RunAsync($"Submitting atomic batch. Operation ID {id:D}.",async (ct,version)=>
        {
            while(approvedRows.Count>0)
            {
                ct.ThrowIfCancellationRequested();
                selected.Clear();
                selected.UnionWith(batchPreview.Rows.Where(row=>approvedRows.ContainsKey(row.Source.Identity)).Take(BatchLimit)
                    .Select(row=>row.Source.Identity));
                var command=new CustomerImportExecutionCommand(scope.Company.CompanyId,id,sourceSystem,info.Sha256,worksheet!,
                    new Dictionary<LegacyCustomerField,string>(mapping),sourceDecisions.ToArray(),destinationDecisions.ToArray(),
                    batchPreview.Fingerprint,selected.ToArray(),
                    batchPreview.Rows.Where(row=>!selected.Contains(row.Source.Identity)).Select(row=>row.Source.Identity).ToArray(),
                    invalidExcluded.ToArray(),sameYear.Where(pair=>selected.Contains(pair.Key))
                        .Select(pair=>new CustomerImportSameYearReview(pair.Key,pair.Value.Reason)).ToArray(),CustomerImportDestinationMatching.Rules);
                operation=id;
                await using var file=File.OpenRead(sourcePath);
                uncertain=true;
                var result=await Task.Run(()=>executor.ExecuteAsync(command,info.FileName,file,ct),CancellationToken.None);
                if(version!=generation) return;
                if(result.Receipt is { } committed && result.Status==CustomerImportExecutionStatus.Completed)
                {
                    ShowCommitted(committed,command.Selected);
                    foreach(var identity in command.Selected) approvedRows.Remove(identity);
                    if(approvedRows.Count==0)
                    {
                        Say("All approved records were processed.");
                        return;
                    }
                    var accepted=initial.Rows.Where(row=>completed.Contains(row.Source.Identity))
                        .Select(row=>row.Source.Fingerprint).ToHashSet();
                    destinationDecisions.RemoveAll(decision=>accepted.Contains(decision.CandidateFingerprint));
                    var refreshed=await matcher.PreviewAsync(new(scope.Company.CompanyId,info,source,destinationDecisions.ToArray()),ct);
                    if(!Current(version,ct)) return;
                    if(refreshed.Preview is not {MappingPersistenceAvailable:true,RejectedDecisions.Count:0} next ||
                        next.Rows.Count(row=>approvedRows.TryGetValue(row.Source.Identity,out var original) &&
                            CanUploadWithoutReview(row) && row.Action==original.Action &&
                            row.CustomerId==original.CustomerId && row.CustomerVersion==original.CustomerVersion &&
                            row.BillingAddressId==original.BillingAddressId && row.ContactId==original.ContactId &&
                            row.Source.Fingerprint==original.Source.Fingerprint && row.Changes.SequenceEqual(original.Changes) &&
                            (!row.RequiresSameYearSourceReview || row.EvidenceFingerprint==original.EvidenceFingerprint))!=approvedRows.Count)
                    {
                        Say("Earlier batches committed. Remaining records need fresh approval because destination evidence changed.");
                        return;
                    }
                    batchPreview=next;
                    preview=next;
                    id=Guid.NewGuid();
                    continue;
                }
                uncertain=result.Status==CustomerImportExecutionStatus.CommitUnknown;
                if(!uncertain)
                {
                    operation=null;
                    preview=null;
                    stage=3;
                }
                Say(result.Status switch
                {
                    CustomerImportExecutionStatus.CommitUnknown=>$"Commit outcome is uncertain. Keep operation ID {id:D} and use read-only lookup.",
                    CustomerImportExecutionStatus.CancelledBeforeCommit=>"Execution was cancelled before commit. Refresh the preview before another approval.",
                    CustomerImportExecutionStatus.StalePreview=>"Evidence changed. Refresh and review the preview before approving again.",
                    _=>$"The import did not return a committed receipt ({result.Status}, {result.Code}). Review the preview before proceeding."
                });
                return;
            }
        },isSubmission:true);
    }

    private void RenderRecovery()
    {
        body.Children.Add(Label($"The write outcome is uncertain for {operation:D}. A replacement submission is blocked. Lookup only reads committed results."));
        footer.Children.Add(Row(Button("Look up operation",()=>LookupAsync(operation))));
    }

    private async Task LookupAsync(Guid? id)
    {
        if(id is null || workspace is null || Scope is not {Ready:true} scope) return;
        await RunAsync("Looking up the committed result…",async (ct,version)=>
        {
            var result=await workspace.LookupAsync(scope.Company.CompanyId,id.Value,ct);
            if(!Current(version,ct)) return;
            if(result.Status==CustomerImportExecutionStatus.Completed && result.Receipt is { } committed)
            {
                var sameSession=uncertain && operation==id;
                if(sameSession) ShowCommitted(committed,selected.ToArray());
                else
                {
                    recoveredReceipt=committed;
                    Say($"Committed operation {id:D}, batch {committed.BatchId:D}. An earlier source session cannot be restored from the operation ID.");
                }
            }
            else Say($"No authorized committed receipt was recovered ({result.Status}, {result.Code}). Absence alone does not establish rollback.");
        });
    }

    private CustomerImportReceipt? recoveredReceipt;

    private void ShowCommitted(CustomerImportReceipt committed,IEnumerable<LegacyCustomerIdentity> identities)
    {
        receipt=committed;
        completedBatches.Add(committed);
        completed.UnionWith(identities);
        completedByCompany[committed.CompanyId]=new(completed);
        uncertain=false;
        stage=5;
        Say("The atomic batch committed successfully.");
    }

    private void RenderResult()
    {
        if(receipt is not { } committed) return;
        DisplayReceipt(committed);
        body.Children.Add(Label($"Source {parsed?.Source?.FileName}  •  Destination {Scope?.Company.Name}  •  {completed.Count} identities completed in this session"));
        body.Children.Add(Label("Committed batch references for this company\n"+string.Join("\n",
            completedBatches.Where(b=>b.CompanyId==committed.CompanyId).Select(b=>b.BatchId.ToString("D")))));
        if(Scope?.History==true)
        {
            body.Children.Add(Row(Button("View Import History",()=>Navigate?.Invoke("customer-import-history",null)),
                Button("View batch details",()=>Navigate?.Invoke("customer-import-history",committed.BatchId))));
            if(Scope.Export) body.Children.Add(Button("Open batch details for validation export",
                ()=>Navigate?.Invoke("customer-import-history",committed.BatchId)));
        }
        footer.Children.Add(Row(Button("Prepare next batch",async ()=>
        {
            selected.Clear(); excluded.Clear(); invalidExcluded.Clear(); sameYear.Clear();
            var accepted=preview?.Rows.Where(r=>completed.Contains(r.Source.Identity)).Select(r=>r.Source.Fingerprint).ToHashSet();
            destinationDecisions.RemoveAll(d=>accepted?.Contains(d.CandidateFingerprint)==true);
            stage=3; preview=null; destinationPage=1;
            await RefreshPreviewAsync();
        }),Button("Start new import",StartNew)));
        if(Scope is {History:true,Export:true} && preview is { } current &&
            !current.Rows.Any(CanUploadWithoutReview))
            footer.Children.Add(Button("Generate final CSV reports",GenerateFinalReportsAsync));
    }

    private Task GenerateFinalReportsAsync()=>RunAsync("Preparing committed customer import reports…",async (ct,version)=>
    {
        if(Scope is not {History:true,Export:true} scope || workspace is null || history is null ||
            preview is not { } current || parsed?.Source is not { } file) return;
        var scopes=await workspace.ScopesAsync(ct);
        if(!Current(version,ct) || !scopes.Any(s=>s.Company.CompanyId==scope.Company.CompanyId && s.History && s.Export)) return;
        var batches=completedBatches.Where(b=>b.CompanyId==scope.Company.CompanyId).DistinctBy(b=>b.BatchId).ToArray();
        var outcomes=new Dictionary<(string?,string?),(CustomerImportBatchHistory Batch,CustomerImportOutcomeHistory Outcome)>();
        foreach(var batch in batches)
        {
            var details=await history.ReadAsync(new(scope.Company.CompanyId,batch.BatchId,PageSize:100),ct);
            if(!Current(version,ct)) return;
            if(details.Status!=CustomerImportExecutionStatus.Completed || details.Batches.SingleOrDefault() is not { } saved ||
                saved.FileFingerprint!=file.Sha256 || saved.SourceSystem!=sourceSystem)
            {Say("The committed batch evidence is unavailable. No reports were written.");return;}
            var allRows=details.Outcomes.ToList();
            for(var page=2;allRows.Count<details.Total;page++)
            {
                var next=await history.ReadAsync(new(scope.Company.CompanyId,batch.BatchId,Page:page,PageSize:100),ct);
                if(!Current(version,ct)) return;
                if(next.Status!=CustomerImportExecutionStatus.Completed || next.Outcomes.Count==0)
                {Say("The committed outcome evidence is incomplete. No reports were written.");return;}
                allRows.AddRange(next.Outcomes);
            }
            foreach(var item in allRows.Where(x=>x.Outcome is "Inserted" or "Updated" or "Unchanged"))
                if(!outcomes.TryAdd((item.LegacyCompanyCode,item.LegacyCustomerCode),(saved,item)))
                {Say("Duplicate committed identity evidence was found. No reports were written.");return;}
        }
        if(outcomes.Count!=completed.Count || outcomes.Count!=batches.Sum(b=>b.Inserted+b.Updated+b.Unchanged))
        {Say("The committed outcome count does not match the current session. No reports were written.");return;}
        var success=new List<string>();
        var failure=new List<string>();
        var complete=new List<string>();
        const string header="Legacy company,Legacy customer,Source year,Source rows,Proposed action,Outcome,Detail,Batch ID,Operation ID,Actor ID,Completed UTC";
        foreach(var row in current.Rows)
        {
            var key=(row.Source.Identity.CompanyCode,row.Source.Identity.CustomerCode);
            if(outcomes.TryGetValue(key,out var item))
            {
                var o=item.Outcome;
                var line=ImportReportLine(key.CompanyCode,key.CustomerCode,o.SourceYear?.ToString(),o.SourceRowsJson,
                    o.ProposedAction,o.Outcome,o.ChangedFieldsJson,o.BatchId.ToString(),item.Batch.OperationId.ToString(),
                    item.Batch.ActorId.ToString(),item.Batch.CompletedUtc?.ToString("O"));
                success.Add(line);complete.Add(line);
            }
            else
            {
                var detail=string.Join(" | ",row.Conflicts.Where(c=>c.RequiresResolution)
                    .Select(c=>c.Message+" "+string.Join(", ",c.ValidationFields??[]))
                    .Concat(row.Source.Diagnostics.Where(d=>d.Severity==ImportSeverity.Error).Select(d=>d.Code+": "+d.Message))
                    .Concat(row.Source.Conflicts.Where(c=>c.RequiresResolution).Select(c=>c.Kind+" / "+c.Field)).Distinct());
                var line=ImportReportLine(key.CompanyCode,key.CustomerCode,row.Source.SelectedYear?.StartYear.ToString(),
                    string.Join("; ",row.Source.SelectedRows.Select(r=>$"{r.Worksheet}:{r.Row}")),row.Action.ToString(),
                    "Excluded",detail);
                failure.Add(line);complete.Add(line);
            }
        }
        if(success.Count!=outcomes.Count || complete.Count!=current.Rows.Count)
        {Say("The report population could not be reconciled. No reports were written.");return;}
        var stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss",System.Globalization.CultureInfo.InvariantCulture);
        var company=string.Concat(scope.Company.Name.Select(c=>char.IsAsciiLetterOrDigit(c)?char.ToUpperInvariant(c):'_'));
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"ImportReports","CustomerImport",company,
            stamp+"_"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            async Task Save(string kind,IEnumerable<string> lines)=>await SaveCsvAsync(
                Path.Combine(folder,$"Customer_Import_{kind}_{company}_{stamp}.csv"),lines.ToArray(),ct);
            await Save("Success",success.Prepend(header));
            await Save("Failure",failure.Prepend(header));
            await Save("Complete",complete.Prepend(header));
            await Save("Summary",[
                "Metric,Value",ImportReportLine("Destination",scope.Company.Name),ImportReportLine("Workbook",file.FileName),
                ImportReportLine("Fingerprint",file.Sha256),ImportReportLine("Source system",sourceSystem),
                ImportReportLine("Distinct identities",complete.Count.ToString()),
                ImportReportLine("Inserted",batches.Sum(b=>b.Inserted).ToString()),
                ImportReportLine("Updated",batches.Sum(b=>b.Updated).ToString()),
                ImportReportLine("Unchanged",batches.Sum(b=>b.Unchanged).ToString()),
                ImportReportLine("Excluded",failure.Count.ToString()),ImportReportLine("Committed batches",batches.Length.ToString()),
                ImportReportLine("Success percent",(complete.Count==0?0m:100m*success.Count/complete.Count).ToString("F2",System.Globalization.CultureInfo.InvariantCulture)),
                ImportReportLine("Evidence limitation","Historical field values and session exclusions cannot be reconstructed from committed history alone.")]);
            Say("Four CSV reports saved to "+folder);
        }
        catch(IOException){Say("Report writing failed. Committed customer imports remain recorded. Check "+folder);}
        catch(UnauthorizedAccessException){Say("Report folder access was denied. Committed customer imports remain recorded.");}
    });

    private static string ImportReportLine(params string?[] values)=>string.Join(",",values.Select(value=>
    {
        var text=value??"";
        if(text.StartsWith('\t') || text.StartsWith('\r') || text.StartsWith('\n') ||
            text.TrimStart() is {Length:>0} trimmed && trimmed[0] is '=' or '+' or '-' or '@') text="'"+text;
        return "\""+text.Replace("\"","\"\"")+"\"";
    }));

    internal Action<string,Guid?>? Navigate {get;set;}

    private void DisplayReceipt(CustomerImportReceipt item)
    {
        body.Children.Add(Label($"Batch {item.BatchId:D}\nOperation {item.OperationId:D}\nCompleted {item.CompletedUtc:yyyy-MM-dd HH:mm:ss} UTC"));
        body.Children.Add(Row(Card("Inserted",item.Inserted),Card("Updated",item.Updated),Card("Unchanged",item.Unchanged),
            Card("Skipped",item.Skipped),Card("Invalid",item.Invalid),Card("Blocked",item.Blocked),Card("Rejected",item.Rejected),
            Card("Failed",item.Failed),Card("Mapping writes",item.MappingWrites),Card("Baseline writes",item.BaselineWrites)));
    }

    private void RenderTemplate()
    {
        body.Children.Add(Label("Legacy-compatible UTF-8 CSV template"));
        body.Children.Add(Label("Set customer and company codes to Text before entering or importing leading zeros. Required legacy fields are code, name, ay and cocode. Leave excluded amount columns blank."));
        var fields=Table(LegacyCustomerSource.Columns.Select(c=>new {c.Header,c.Usage,c.Destination,
            Requirement=c.Required?"Required":"Optional"}),("Header","Header"),("Requirement","Requirement"),("Usage","Usage"),("Destination","Destination"));
        // The fixed legacy field catalog fits in the workspace's outer scroll region.
        fields.ClearValue(MaxHeightProperty);
        ScrollViewer.SetVerticalScrollBarVisibility(fields,ScrollBarVisibility.Disabled);
        body.Children.Add(fields);
        if(Scope is not null) footer.Children.Add(Row(Button("Save CSV template",SaveTemplateAsync)));
        if(Scope is not null)
            footer.Children.Add(Button("Save Product Item Master template",SaveProductTemplateAsync));
    }

    private Task SaveTemplateAsync()=>RunAsync("Checking template download authorization…",async (ct,version)=>
    {
        var companyId=Scope!.Company.CompanyId;
        var scopes=await workspace!.ScopesAsync(ct);
        if(!Current(version,ct)) return;
        if(!scopes.Any(s=>s.Company.CompanyId==companyId)){Say("Template download authorization is unavailable.");return;}
        var dialog=ExportDialog("legacy-customer-template.csv");
        if(dialog.ShowDialog(Window.GetWindow(this))!=true){Say("Template download cancelled.");return;}
        await SaveCsvAsync(dialog.FileName,[string.Join(",",LegacyCustomerSource.Columns.Select(c=>c.Header))],ct);
        Say("Customer template saved.");
    });

    private void RenderHistory()
    {
        var lookup=Input(historyOperation?.ToString("D")??"",36,280);
        body.Children.Add(Row(Label("Operation ID"),lookup,Button("Filter history",()=>
        {
            if(!TryOperationId(lookup.Text,out var id)) return Task.CompletedTask;
            historyOperation=id;historyBatch=null;historyOutcome=null;historyPage=1;return LoadHistoryAsync();
        }),Button("Look up my committed receipt",()=>
        {
            if(!TryOperationId(lookup.Text,out var id) || id is null){Say("Enter an operation ID to recover its receipt.");return Task.CompletedTask;}
            historyOperation=id;
            recoveredReceipt=null;
            return LookupAsync(id);
        }),Button("Reset history",()=>
        {
            historyOperation=null;historyBatch=null;historyOutcome=null;historyPage=1;recoveredReceipt=null;return LoadHistoryAsync();
        })));
        if(recoveredReceipt is { } recovered && recovered.CompanyId==Scope?.Company.CompanyId) DisplayReceipt(recovered);
        footer.Children.Add(Row(Button("Refresh history",LoadHistoryAsync)));
        if(historyResult is not { } report) return;
        if(historyBatch is null)
        {
            var grid=Table(report.Batches,("Batch","Id"),("Source filename","FileName"),("Source system","SourceSystem"),
                ("Actor ID","ActorId"),("Completed UTC","CompletedUtc"),("Status","Status"),("Inserted","Inserted"),
                ("Updated","Updated"),("Unchanged","Unchanged"),("Excluded","Skipped"),("Invalid","Invalid"),
                ("Blocked","Blocked"),("Rejected","Rejected"),("Failed","Failed"));
            foreach(var column in grid.Columns)
                column.Header=new TextBlock {Text=(string)column.Header,TextWrapping=TextWrapping.Wrap};
            body.Children.Add(grid);
            var details=Button("Open batch details",async ()=>
            {
                if(grid.SelectedItem is CustomerImportBatchHistory batch) await OpenHistoryBatchAsync(batch.Id);
            });
            details.IsEnabled=false;
            grid.SelectionChanged+=(_,_)=>details.IsEnabled=grid.SelectedItem is CustomerImportBatchHistory;
            body.Children.Add(details);
        }
        else if(report.Batches.FirstOrDefault() is { } batch)
        {
            body.Children.Add(Label($"Batch {batch.Id:D}  •  {batch.Status}\nOperation {batch.OperationId:D}\n"+
                $"{batch.FileName} / {batch.Worksheet}  •  {batch.SourceSystem}  •  Actor {batch.ActorId:D}\n"+
                $"Completed {batch.CompletedUtc:yyyy-MM-dd HH:mm:ss} UTC  •  Source SHA-256 {batch.FileFingerprint}"));
            var filter=Choices(new[]{"All outcomes","Inserted","Updated","Unchanged","Skipped","Invalid","Blocked","Rejected","Failed"});
            filter.SelectedItem=historyOutcome??"All outcomes";
            body.Children.Add(Row(Button("Back to batch list",()=>
            {
                historyBatch=null;historyOutcome=null;historyPage=1;return LoadHistoryAsync();
            }),filter,Button("Filter outcomes",()=>
            {
                historyOutcome=filter.SelectedIndex>0?filter.SelectedItem as string:null;
                historyPage=1;return LoadHistoryAsync();
            })));
            var outcomes=Table(report.Outcomes,("Legacy company","LegacyCompanyCode"),("Legacy customer","LegacyCustomerCode"),
                ("Source year","SourceYear"),("Proposal","ProposedAction"),("Actual outcome","Outcome"),("Review","ResolutionCategory"));
            outcomes.SelectionMode=DataGridSelectionMode.Extended;
            body.Children.Add(outcomes);
            var viewOutcome=Button("View selected outcome details",()=>
            {
                if(outcomes.SelectedItem is not CustomerImportOutcomeHistory item) return;
                var details=new StackPanel();
                details.Children.Add(Label($"Outcome {item.Id:D}  •  {item.Outcome}\nCustomer {item.CustomerId:D}\n"+
                    $"Source references {item.SourceRowsJson}\nChanged fields {item.ChangedFieldsJson}\nEvidence SHA-256 {item.EvidenceFingerprint}"));
                ReviewWindow("Persisted outcome details",details).ShowDialog();
            });
            viewOutcome.IsEnabled=false;
            outcomes.SelectionChanged+=(_,_)=>viewOutcome.IsEnabled=outcomes.SelectedItem is CustomerImportOutcomeHistory;
            body.Children.Add(viewOutcome);
            if(Scope?.Export==true)
            {
                var export=Button("Export selected outcome rows as CSV",()=>
                    ExportAsync(batch.Id,outcomes.SelectedItems.Cast<CustomerImportOutcomeHistory>().Select(r=>r.Id).ToArray()));
                export.IsEnabled=false;
                outcomes.SelectionChanged+=(_,_)=>export.IsEnabled=outcomes.SelectedItems.Count>0;
                body.Children.Add(export);
            }
        }
        if(report.Total==0)
        {
            body.Children.Add(Label(historyBatch is null && historyOperation is null
                ?"No import history yet. Completed customer import batches will appear here."
                :"No records match the current history filter."));
            body.Children.Add(Label("0 records"));
        }
        else body.Children.Add(Pager(historyPage,report.Total,page=>{historyPage=page;_=LoadHistoryAsync();}));
    }

    internal Task OpenHistoryBatchAsync(Guid batch)
    {
        historyBatch=batch;historyPage=1;historyOutcome=null;historyOperation=null;
        return LoadHistoryAsync();
    }

    private Task LoadHistoryAsync()
    {
        if(history is null || Scope is not {Ready:true,History:true} scope) return Task.CompletedTask;
        historyResult=null;
        return RunAsync("Reading authorized import history…",async (ct,version)=>
        {
            var result=await history.ReadAsync(new(scope.Company.CompanyId,historyBatch,historyOperation,historyOutcome,historyPage,PageSize),ct);
            if(!Current(version,ct)) return;
            if(result.Status==CustomerImportExecutionStatus.Completed) historyResult=result;
            Say(result.Status switch
            {
                CustomerImportExecutionStatus.Completed=>"Committed import history.",
                CustomerImportExecutionStatus.Forbidden=>"You do not have permission to view history for this destination company, or the company is no longer available.",
                CustomerImportExecutionStatus.SchemaUnavailable=>"Customer Import history requires a ready installation and import schema.",
                CustomerImportExecutionStatus.SessionRequired=>"Your session is unavailable. Sign in to view import history.",
                CustomerImportExecutionStatus.InvalidInput=>"The history request has an invalid company scope or filter.",
                CustomerImportExecutionStatus.Blocked=>"The requested batch is unavailable in this destination company.",
                _=>"Import history could not be loaded. Refresh or check application diagnostics."
            });
        });
    }

    private bool TryOperationId(string value,out Guid? id)
    {
        id=null;
        if(string.IsNullOrWhiteSpace(value)) return true;
        if(Guid.TryParse(value,out var parsedId) && parsedId!=Guid.Empty){id=parsedId;return true;}
        Say("Enter a valid operation ID.");
        return false;
    }

    private Task ExportAsync(Guid batch,Guid[] ids)
    {
        if(ids.Length==0){Say("Select stored outcome rows on this page to export.");return Task.CompletedTask;}
        if(history is null || Scope is not {Ready:true,History:true,Export:true} scope) return Task.CompletedTask;
        return RunAsync($"Authorizing export of {ids.Length} persisted outcomes from batch {batch:D}…",async (ct,version)=>
        {
            var result=await history.ExportAsync(new(scope.Company.CompanyId,batch,ids),ct);
            if(!Current(version,ct)) return;
            if(result.Status!=CustomerImportExecutionStatus.Completed){Say($"Export unavailable ({result.Status}).");return;}
            var dialog=ExportDialog($"customer-import-{batch:D}.csv");
            if(dialog.ShowDialog(Window.GetWindow(this))!=true){Say("Validation export cancelled.");return;}
            await SaveCsvAsync(dialog.FileName,result.CsvLines,ct);
            Say($"Exported {ids.Length} persisted outcomes. Import identifier columns as text to preserve leading zeros.");
        });
    }

    private static SaveFileDialog ExportDialog(string name)=>new(){FileName=name,Filter="CSV (*.csv)|*.csv",
        DefaultExt=".csv",AddExtension=true,OverwritePrompt=false};

    private static async Task SaveCsvAsync(string fileName,IReadOnlyList<string> lines,CancellationToken ct)
    {
        await using var stream=new FileStream(fileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await using var output=new StreamWriter(stream,new UTF8Encoding(false));
        await output.WriteAsync((string.Join("\r\n",lines)+"\r\n").AsMemory(),ct);
    }

    private static Border Card(string title,int number)
    {
        var summary=Label($"{title}\n{number:N0}");
        summary.FontWeight=FontWeights.SemiBold;
        var card=new Border{Child=summary,MinWidth=105,Margin=new Thickness(0,0,8,4),Padding=new Thickness(8,3,8,3),
            CornerRadius=new CornerRadius(5)};
        card.SetResourceReference(BackgroundProperty,"Palette.InvoiceHeading");
        return card;
    }

    private static WrapPanel Pager(int page,int total,Action<int> change)
    {
        var last=Math.Max(1,(total+PageSize-1)/PageSize);
        var previous=Button("Previous page",()=>change(page-1));
        previous.IsEnabled=page>1;
        var next=Button("Next page",()=>change(page+1));
        next.IsEnabled=page<last;
        return Row(previous,Label($"Page {page} of {last}  •  {total:N0} records"),next);
    }

    private Window ReviewWindow(string title,StackPanel content)=>new()
    {
        Title=title,Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
        Width=900,Height=630,MinWidth=490,MinHeight=320,ShowInTaskbar=false,
        Content=new ScrollViewer {Content=content,Padding=new Thickness(14),VerticalScrollBarVisibility=ScrollBarVisibility.Auto}
    };

    private sealed record Choice<T>(T Value,string Caption)
    {
        public override string ToString()=>Caption;
    }
}
