using System.IO;
using System.Windows.Controls;
using GTS.Billing.Application;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView
{
    private void RenderUpload()
    {
        body.Children.Add(Label("Insert new customers and update reliably matched customers. The latest eligible source financial year takes priority. Duplicate identities are consolidated, and conflicts require review. Existing customer identities and valid values survive blank incoming fields. Financial amounts are excluded."));
        var system=Input(sourceSystem,64);
        body.Children.Add(Row(Label("Source system"),system));
        body.Children.Add(Label("Reuse the same namespace for the same legacy system across files. Use up to 64 ASCII letters, digits, dots, underscores or hyphens."));
        body.Children.Add(Label("XLSX or UTF-8 CSV. Limits include 16 MiB, 8 worksheets, 128 columns and 50,000 rows. Formula contents are excluded."));
        body.Children.Add(Button("Choose source file",()=>UploadAsync(system.Text)));
        var lookup=Input("",36,280);
        body.Children.Add(Row(Label("Recover a prior operation"),lookup,Button("Look up my committed receipt",()=>
        {
            if(!TryOperationId(lookup.Text,out var id) || id is null){Say("Enter the operation ID.");return Task.CompletedTask;}
            recoveredReceipt=null;
            return LookupAsync(id);
        })));
        if(recoveredReceipt is { } recovered && recovered.CompanyId==Scope?.Company.CompanyId) DisplayReceipt(recovered);
        if(parsed?.Source is { } file)
            body.Children.Add(Label($"{file.FileName}  •  {file.Length:N0} bytes  •  {file.Format}\nSHA-256 {file.Sha256}"));
        if(parsed is null) return;
        AddDiagnostics(parsed.Diagnostics);
        var sheets=Choices(parsed.Sheets.Select(s=>s.Name));
        sheets.SelectedItem=worksheet;
        body.Children.Add(Row(Label("Worksheet"),sheets));
        footer.Children.Add(Row(Button("Next · Mapping",()=>
        {
            var systemId=system.Text.Trim().ToUpperInvariant();
            var sheet=sheets.SelectedItem as string;
            if(systemId.Length==0 || systemId.Any(c=>!char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c) && c is not ('.' or '_' or '-')))
            {Say("Enter a valid source-system namespace.");return;}
            if(parsed.HasStructuralErrors || sheet is null){Say("Resolve structural errors and select a worksheet.");return;}
            var inputChanged=sourceSystem!=systemId || worksheet!=sheet;
            if(completedBatches.Count>0 && inputChanged)
            {Say("Start a new session to change the worksheet or namespace after a completed batch.");return;}
            if(inputChanged && (mapping.Count>0 || normalized is not null))
            {
                if(!Confirm("Changing worksheet or namespace clears validation and review decisions. Continue?")) return;
                mapping.Clear(); sourceDecisions.Clear(); source=null; normalized=null; ClearDestination();
            }
            sourceSystem=systemId;
            worksheet=sheet;
            stage=1;
            Render();
        })));
    }

    private async Task UploadAsync(string namespaceInput)
    {
        if(reader is null) return;
        if(completedBatches.Count>0){Say("Start a new session to load a different file.");return;}
        var dialog=new OpenFileDialog {Filter="Customer source (*.xlsx;*.csv)|*.xlsx;*.csv",CheckFileExists=true};
        if(dialog.ShowDialog(System.Windows.Window.GetWindow(this))!=true ||
            parsed is not null && !Confirm("Replace the source file and clear existing review decisions?")) return;
        await RunAsync("Reading and validating source structure…",async (ct,version)=>
        {
            var result=await Task.Run(async ()=>
            {
                await using var file=File.OpenRead(dialog.FileName);
                return await reader.ReadAsync(Path.GetFileName(dialog.FileName),file,cancellationToken:ct);
            },ct);
            if(!Current(version,ct)) return;
            ResetSession();
            sourceSystem=namespaceInput;
            path=dialog.FileName;
            parsed=result;
            worksheet=result.Sheets.Count==1?result.Sheets[0].Name:null;
            Say(result.HasStructuralErrors?"Source structure contains errors.":"Source loaded. Select the worksheet and continue.");
        });
    }

    private void RenderMapping()
    {
        var sheet=parsed!.Sheets.Single(s=>s.Name==worksheet);
        var headers=sheet.Columns.Where(c=>c.Header.Kind==ImportCellKind.Text).Select(c=>c.Header.Value?.Trim()??"").ToArray();
        var definitions=LegacyCustomerSource.Columns;
        var rows=definitions.Select(d=>
        {
            var header=mapping.GetValueOrDefault(d.Field,d.Header);
            var exists=headers.Contains(header,StringComparer.OrdinalIgnoreCase);
            return new {Source=exists?header:"",Expected=d.Header,Field=d.Destination??d.Field.ToString(),
                Requirement=d.Required?"Required":"Optional",Usage=d.Usage,Status=exists?"Present":d.Required?"Missing required header":"Absent"};
        }).ToArray();
        body.Children.Add(Table(rows,("Source column","Source"),("Legacy header","Expected"),("Field","Field"),
            ("Requirement","Requirement"),("Use","Usage"),("Mapping status","Status")));
        var knownHeaders=definitions.Select(d=>mapping.GetValueOrDefault(d.Field,d.Header));
        body.Children.Add(Label("Unmapped headers • "+string.Join(", ",headers.Except(knownHeaders,StringComparer.OrdinalIgnoreCase))));
        var writable=definitions.Where(d=>d.Usage is LegacyFieldUsage.MasterCandidate or LegacyFieldUsage.Provenance).ToArray();
        if(Scope?.Resolve==true && completedBatches.Count==0)
        {
            var field=Choices(writable.Select(d=>d.Header));
            var headerChoice=Choices(headers.Where(h=>!definitions.Any(d=>d.Header.Equals(h,StringComparison.OrdinalIgnoreCase) &&
                d.Usage is LegacyFieldUsage.Unsupported or LegacyFieldUsage.ExcludedFinancial)).Distinct(StringComparer.OrdinalIgnoreCase));
            body.Children.Add(Row(Label("Override mapping"),field,headerChoice,Button("Apply",()=>
            {
                if(field.SelectedItem is not string target || headerChoice.SelectedItem is not string incoming) return;
                if(sourceDecisions.Count+destinationDecisions.Count>0 && !Confirm("Changing mapping clears existing review decisions. Continue?")) return;
                mapping[writable.Single(d=>d.Header==target).Field]=incoming;
                InvalidateMapping();
            }),Button("Reset overrides",()=>
            {
                if(mapping.Count==0 || !Confirm("Reset column overrides and clear downstream review?")) return;
                mapping.Clear(); InvalidateMapping();
            })));
        }
        if(normalized is not null) AddDiagnostics(normalized.Diagnostics.Where(d=>d.Scope==ImportDiagnosticScope.Header));
        footer.Children.Add(Row(Button("Continue to final approval",PrepareUploadAsync),
            Button("Inspect source details",ValidateSourceAsync)));
    }

    private async Task PrepareUploadAsync()
    {
        await ValidateSourceAsync();
        if(stage!=2 || source is null || source.RejectedResolutions.Count!=0) return;
        await RefreshPreviewAsync();
        if(stage==3 && preview is not null) PrepareUploadBatch();
    }

    private void InvalidateMapping()
    {
        sourceDecisions.Clear(); source=null; normalized=null; ClearDestination(); Render();
    }

    private void AddDiagnostics(IEnumerable<ImportDiagnostic> diagnostics)
    {
        var visible=diagnostics.Take(PageSize+1).ToArray();
        if(visible.Length==0) return;
        body.Children.Add(Table(visible.Take(PageSize).Select(d=>new {d.Severity,d.Code,d.Message,
            Location=$"{d.Location.Worksheet} / row {d.Location.Row} / column {d.Location.Column}"}),
            ("Severity","Severity"),("Code","Code"),("Location","Location"),("Diagnostic","Message")));
        if(visible.Length>PageSize) body.Children.Add(Label("First 50 diagnostics shown. Review row-specific diagnostics in source validation."));
    }

    private Task ValidateSourceAsync()=>RunAsync("Normalizing and consolidating source rows…",async (ct,version)=>
    {
        var sheet=parsed!.Sheets.Single(s=>s.Name==worksheet);
        var info=parsed.Source!;
        var map=new Dictionary<LegacyCustomerField,string>(mapping);
        var decisions=sourceDecisions.ToArray();
        var system=sourceSystem;
        var result=await Task.Run(()=>
        {
            var input=LegacyCustomerSource.Normalize(sheet,map,ct);
            var validated=input.Diagnostics.Any(d=>d.Scope==ImportDiagnosticScope.Header && d.Severity==ImportSeverity.Error)
                ?null:LegacyCustomerConsolidation.Build(info,system,input,decisions,ct);
            return (input,validated);
        },ct);
        if(!Current(version,ct)) return;
        normalized=result.input;
        source=result.validated;
        if(source is null){Say("Correct the mapping diagnostics before continuing.");return;}
        sourcePage=1; stage=2;
        Say(source.RejectedResolutions.Count==0?"Source validation complete. Review evidence and decisions.":
            "One or more source decisions were rejected. Clear rejected decisions before matching.");
    });

    private void RenderSource()
    {
        if(source is null){body.Children.Add(Button("Validate source",ValidateSourceAsync));return;}
        var report=source.Summary;
        body.Children.Add(Label($"{report.SourceRows:N0} source rows  •  {report.ValidIdentities:N0} distinct valid identities  •  {report.RepeatedIdentities:N0} repeated identities\n"+
            $"{report.LatestYearRows:N0} latest-year rows  •  {report.OlderYearRows:N0} older-year rows  •  {report.IdenticalLatestDuplicateRows:N0} identical latest duplicates  •  {report.CompatibleConsolidatedIdentities:N0} compatible consolidations\n"+
            $"{report.InvalidIdentityRows:N0} invalid-identity rows  •  {report.InvalidIdentities:N0} invalid identities  •  {report.ReviewRequiredIdentities:N0} review required  •  {report.BlockedIdentities:N0} blocked  •  {report.SkippedIdentities:N0} skipped\n"+
            $"{report.CrossYearIdentityConflicts:N0} cross-year conflicts  •  {report.SharedGstinFindings:N0} shared GSTIN findings  •  {report.ReadyForMatchingIdentities:N0} ready for matching"));
        var query=Input(sourceQuery);
        var reasonFilter=RenderReasons(source.Candidates.SelectMany(c=>CustomerImportReview.Source(c)
            .Select(reason=>(c.Identity,reason))),source.Candidates.Count,sourceReason);
        var filter=Choices(new object[]{"All statuses"}.Concat(Enum.GetValues<LegacySourceStatus>().Cast<object>()));
        filter.SelectedItem=(object?)sourceFilter??"All statuses";
        body.Children.Add(Row(Label("Search identity"),query,filter,reasonFilter,Button("Apply filter",()=>
        {
            sourceQuery=query.Text.Trim();sourceFilter=filter.SelectedItem as LegacySourceStatus?;
            sourceReason=(reasonFilter.SelectedItem as Choice<string?>)?.Value;sourcePage=1;Render();
        })));
        var rows=source.Candidates.Where(c=>(sourceFilter is null || c.Status==sourceFilter) &&
            (sourceReason is null || CustomerImportReview.Source(c).Any(r=>r.Code==sourceReason)) &&
            ($"{c.Identity.CompanyCode} {c.Identity.CustomerCode} {c.Master?.LegalName}".Contains(sourceQuery,StringComparison.OrdinalIgnoreCase))).ToArray();
        var grid=Table(rows.Skip((sourcePage-1)*PageSize).Take(PageSize),("Legacy company","Identity.CompanyCode"),
            ("Legacy code","Identity.CustomerCode"),("Name","Master.LegalName"),("Source year","SelectedYear.StartYear"),("Status","Status"));
        body.Children.Add(grid);
        body.Children.Add(Row(Pager(sourcePage,rows.Length,page=>{sourcePage=page;Render();}),
            Button("Review selected identity",()=>{if(grid.SelectedItem is LegacyCustomerConsolidated row) ReviewSource(row);}),
            Button($"Inspect invalid rows ({source.InvalidIdentityRows.Count:N0})",()=>InspectInvalid(false))));
        if(source.RejectedResolutions.Count>0)
        {
            body.Children.Add(Label(string.Join(", ",source.RejectedResolutions.Select(r=>r.Code).Distinct())));
            if(Scope?.Resolve==true) body.Children.Add(Button("Remove rejected decisions",()=>
            {
                var rejected=source.RejectedResolutions.Select(r=>r.Decision).ToHashSet();
                sourceDecisions.RemoveAll(rejected.Contains);
                ClearDestination();
                return ValidateSourceAsync();
            }));
        }
        else footer.Children.Add(Row(Button("Match destination",RefreshPreviewAsync)));
    }

    private void ReviewSource(LegacyCustomerConsolidated row)
    {
        var panel=new StackPanel();
        panel.Children.Add(Label($"{row.Identity.CompanyCode} / {row.Identity.CustomerCode}  •  Selected year {row.SelectedYear?.StartYear}"));
        var options=row.Conflicts.Select(c=>new Choice<LegacySourceConflict>(c,$"{c.Field} — {c.Kind}")).ToArray();
        var conflict=Choices(options);
        panel.Children.Add(Row(Label("Conflict"),conflict));
        var evidence=new StackPanel();
        panel.Children.Add(evidence);
        var originalButton=Button("View original row and normalized values",()=>InspectSourceRows(row.SourceEvidence));
        panel.Children.Add(originalButton);
        panel.Children.Add(Label(string.Join("\n",row.Diagnostics.Take(PageSize).Select(d=>$"Row {d.Location.Row}: {d.Code} — {d.Message}"))));
        if(row.SharedGstinFindings.Count>0)
            panel.Children.Add(Label(string.Join("\n",row.SharedGstinFindings.Take(PageSize).Select(f=>
                $"{f.Gstin}: shared by {f.Identities.Count} identities"))));
        var window=ReviewWindow("Source identity review",panel);
        conflict.SelectionChanged+=(_,_) =>
        {
            evidence.Children.Clear();
            if(conflict.SelectedItem is not Choice<LegacySourceConflict> entry) return;
            var item=entry.Value;
            var optionRows=item.Options.Select(o=>new {o.Source,Values=string.Join(" | ",o.Values.Select(v=>v??"—")),Option=o}).ToArray();
            var choices=Table(optionRows,("Row","Source.Row"),("Year","Source.Year.StartYear"),("Normalized evidence","Values"));
            evidence.Children.Add(choices);
            if(Scope?.Resolve!=true || completedByCompany.Values.Any(ids=>ids.Contains(row.Identity))) return;
            LegacyResolutionKind[] kinds=item.Field switch
            {
                LegacyReviewField.SourceSelection=>[LegacyResolutionKind.SelectRecord,LegacyResolutionKind.SelectOlderYear,LegacyResolutionKind.Skip],
                LegacyReviewField.HistoricalIdentity=>[LegacyResolutionKind.SelectRecord],
                LegacyReviewField.LegalName or LegacyReviewField.Gstin or LegacyReviewField.Pan=>[LegacyResolutionKind.SelectField],
                LegacyReviewField.CompatibleConsolidation=>[LegacyResolutionKind.AcceptCompatibleConsolidation],
                _ when item.Kind!=LegacyConflictKind.ConsolidatedIdentityConflict=>[LegacyResolutionKind.SelectCoherentGroup],
                _=>[]
            };
            var action=Choices(kinds);
            var reason=Input("",500,260);
            evidence.Children.Add(Row(action,Label("Review reason"),reason,Button("Apply source decision",async ()=>
            {
                if(action.SelectedItem is not LegacyResolutionKind kind || string.IsNullOrWhiteSpace(reason.Text)) return;
                var option=(choices.SelectedItem is { } selectedOption?optionRows.FirstOrDefault(x=>ReferenceEquals(x,selectedOption))?.Option:null);
                if(kind is not (LegacyResolutionKind.Skip or LegacyResolutionKind.AcceptCompatibleConsolidation) && option is null) return;
                if(kind==LegacyResolutionKind.SelectOlderYear && option?.Source.Year is null) return;
                if(destinationDecisions.Count+selected.Count+excluded.Count>0 &&
                    !Confirm("Source changes clear destination review and selection. Continue?")) return;
                var decision=new LegacySourceResolution(row.Identity,item.Id,item.EvidenceFingerprint,kind,
                    kind is LegacyResolutionKind.SelectField or LegacyResolutionKind.SelectRecord or LegacyResolutionKind.SelectCoherentGroup?option?.Source:null,
                    kind==LegacyResolutionKind.SelectOlderYear?option?.Source.Year:null,reason.Text.Trim());
                Replace(sourceDecisions,decision,x=>x.Identity==row.Identity && (x.ConflictId==item.Id || item.Field==LegacyReviewField.SourceSelection));
                ClearDestination();
                window.Close();
                await ValidateSourceAsync();
            })));
        };
        if(options.Length>0) conflict.SelectedIndex=0;
        window.ShowDialog();
    }

    private void InspectSourceRows(IReadOnlyList<LegacyCustomerSourceRow> rows)
    {
        var panel=new StackPanel();
        var page=1;
        void Draw()
        {
            panel.Children.Clear();
            var grid=Table(rows.Skip((page-1)*PageSize).Take(PageSize),("Worksheet","Worksheet"),("Row","Row"),
                ("Year","FinancialYear.StartYear"),("Name","Master.LegalName"));
            panel.Children.Add(grid);
            var detail=new StackPanel();
            grid.SelectionChanged+=(_,_) =>
            {
                detail.Children.Clear();
                if(grid.SelectedItem is not LegacyCustomerSourceRow item) return;
                var evidence=item.Original.Select(pair=>new {Field=pair.Key,Original=pair.Value.Kind is ImportCellKind.Formula
                    ?"(formula excluded)":pair.Value.Value,Kind=pair.Value.Kind});
                detail.Children.Add(Table(evidence,("Field","Field"),("Source value","Original"),("Cell type","Kind")));
                var master=item.Master;
                detail.Children.Add(Label($"Normalized: {master.LegalName} | {master.BillingAddress} | {master.City.City} | {master.City.PossiblePin}\n"+
                    $"Mobile {master.Mobile.Value} ({master.Mobile.State}) • Phone {master.Phone.Value} ({master.Phone.State})\n"+
                    $"GSTIN {master.Gstin.Value} ({master.Gstin.State}) • PAN {master.Pan.Value} ({master.Pan.State})"));
            };
            panel.Children.Add(Pager(page,rows.Count,next=>{page=next;Draw();}));
            panel.Children.Add(detail);
        }
        Draw();
        ReviewWindow("Source row evidence",panel).ShowDialog();
    }
}
