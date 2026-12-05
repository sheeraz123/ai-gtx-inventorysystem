using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Controls;
using GTS.Billing.Application;
using GTS.Billing.Infrastructure;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView
{
    private readonly ComboBox importModule=new()
    {
        ItemsSource=new[]{"Customer Master","Product Item Master"},SelectedIndex=0,MinWidth=170
    };
    private bool IsProductImport=>importModule.SelectedIndex==1;
    private ProductImportExecutor? productImporter;
    private IApplicationSession? productSession;
    private ProductImportPreview? productPreview;
    private ProductImportExecution? productResult;
    private string? productReportFolder;

    internal void ConfigureProductImport(ProductImportExecutor? importer,IApplicationSession? session)
    {productImporter=importer;productSession=session;}

    private Task SaveProductTemplateAsync()=>RunAsync("Checking template access…",async (ct,version)=>
    {
        if(workspace is null || Scope is not {Ready:true} scope) return;
        var scopes=await workspace.ScopesAsync(ct);
        if(!Current(version,ct) || !scopes.Any(s=>s.Company.CompanyId==scope.Company.CompanyId)) return;
        var dialog=ExportDialog("product-item-master-template.csv");
        if(dialog.ShowDialog(System.Windows.Window.GetWindow(this))!=true) return;
        await SaveCsvAsync(dialog.FileName,["itemcode,name,hsn,sunit,tax,rate,prate,cocode,ay,category_code,gst_effective_from"],ct);
        Say("Template saved. Keep item and HSN codes as text. Use YYYY-MM-DD for the GST effective date.");
    });

    private void RenderProductImport()
    {
        heading.Text="Import Product Item Master";
        progress.Text="Upload   ›   Preview   ›   Import   ›   Result";
        if(productResult is { } result)
        {
            body.Children.Add(Label($"Operation {result.OperationId:D}"));
            foreach(var group in result.Outcomes.GroupBy(x=>x.Outcome))
                body.Children.Add(Card(group.Key,group.Count()));
            body.Children.Add(Table(result.Outcomes,("Item code","Code"),("Outcome","Outcome"),("Reason","Reason")));
            if(result.Backup is not null) body.Children.Add(Label($"Verified backup: {result.Backup}"));
            if(productReportFolder is { } folder)
            {
                foreach(var report in Directory.EnumerateFiles(folder,"Product_Import_*.csv").Order(StringComparer.Ordinal))
                {
                    var name=Path.GetFileName(report);
                    footer.Children.Add(Button("Open "+name,()=>Process.Start(new ProcessStartInfo(report){UseShellExecute=true})));
                }
                footer.Children.Add(Button("Open report folder",()=>Process.Start(new ProcessStartInfo(folder){UseShellExecute=true})));
            }
            if(!uncertain) footer.Children.Add(Button("Import another file",StartNew));
            return;
        }
        if(uncertain)
        {
            body.Children.Add(Label($"Outcome uncertain for operation {operation:D}. Review the committed audit evidence before retrying."));
            return;
        }
        footer.Children.Add(Button("Upload product workbook",LoadProductWorkbookAsync));
        if(productPreview is not { } plan) return;
        body.Children.Add(Row(Card("Products",plan.Proposals.Count),Card("Insert",plan.Proposals.Count(p=>p.Action==ProductImportAction.Insert)),
            Card("Update",plan.Proposals.Count(p=>p.Action==ProductImportAction.Update)),
            Card("Unchanged",plan.Proposals.Count(p=>p.Action==ProductImportAction.Unchanged)),
            Card("Rejected",plan.Proposals.Count(p=>p.Action==ProductImportAction.Rejected))));
        body.Children.Add(Row(Card("New HSN",plan.NewHsn),Card("New units",plan.NewUnits),Card("New GST",plan.NewRates)));
        var rows=plan.Proposals.Select(p=>new {p.Source.Code,p.Source.Name,p.Action,
            Reason=string.Join(" ",p.Errors.Select(e=>$"{e.Key}: {e.Value}"))}).ToArray();
        body.Children.Add(Table(rows,("Item code","Code"),("Name","Name"),("Proposal","Action"),("Reason","Reason")));
        var import=Button("Import eligible products",SubmitProductsAsync);
        import.IsEnabled=plan.Proposals.Count is >0 and <=BatchLimit && plan.Proposals.Any(x=>x.Action!=ProductImportAction.Rejected);
        footer.Children.Add(import);
    }

    private Task LoadProductWorkbookAsync()
    {
        if(reader is null || productImporter is null || productSession is null || Scope is not {Ready:true} scope) return Task.CompletedTask;
        var dialog=new OpenFileDialog {Filter="Product workbook (*.xlsx;*.csv)|*.xlsx;*.csv",CheckFileExists=true};
        if(dialog.ShowDialog(System.Windows.Window.GetWindow(this))!=true) return Task.CompletedTask;
        ResetSession();
        return RunAsync("Validating and matching product records…",async (ct,version)=>
        {
            var actor=await productSession.GetCurrentAsync(ct);
            if(actor is null){Say("Sign in to preview products.");return;}
            await using var stream=File.OpenRead(dialog.FileName);
            var read=await reader.ReadAsync(Path.GetFileName(dialog.FileName),stream,cancellationToken:ct);
            var sheet=read.Sheets.FirstOrDefault(s=>s.Name=="ProductItems")??read.Sheets.SingleOrDefault();
            if(read.HasStructuralErrors || read.Source is null || sheet is null)
            {Say("Choose a compatible workbook containing the ProductItems worksheet.");return;}
            var result=await productImporter.PreviewAsync(scope.Company.CompanyId,actor,sheet,read.Source.Sha256,ct);
            if(!Current(version,ct)) return;
            if(result is null){Say("Select the active company and sign in with Product View access.");return;}
            path=dialog.FileName;
            worksheet=sheet.Name;
            parsed=read;
            productPreview=result;
            Say($"{read.Source.FileName} · SHA-256 {read.Source.Sha256}");
        });
    }

    private Task SubmitProductsAsync()
    {
        if(productPreview is not { } plan || path is not { } filePath || parsed?.Source is not { } file ||
            worksheet is not { } sheet || productImporter is null || productSession is null ||
            Scope is not {Ready:true} scope || uncertain) return Task.CompletedTask;
        if(!Confirm($"Import {plan.Proposals.Count(x=>x.Action!=ProductImportAction.Rejected)} eligible products into {scope.Company.Name}? "+
            $"The preview requires up to {plan.NewHsn} new HSN, {plan.NewUnits} new units and {plan.NewRates} new GST definitions.")) return Task.CompletedTask;
        var id=Guid.NewGuid();
        operation=id;
        return RunAsync($"Importing products. Operation {id:D}.",async (ct,version)=>
        {
            var actor=await productSession.GetCurrentAsync(ct);
            if(actor is null){Say("Sign in to import products.");return;}
            await using var stream=File.OpenRead(filePath);
            uncertain=true;
            var result=await productImporter.ExecuteAsync(scope.Company.CompanyId,actor,id,file.FileName,sheet,file.Sha256,
                stream,plan.Fingerprint,ct);
            if(version!=generation) return;
            uncertain=result.Message?.StartsWith("Commit outcome is uncertain",StringComparison.Ordinal)==true;
            productResult=result;
            Say(result.Status==CompanyOutcome.Success?"Product import committed.":result.Message??"Import unavailable.");
            if(result.Status!=CompanyOutcome.Success || workspace is null || !scope.Export) return;
            var scopes=await workspace.ScopesAsync(ct);
            if(!Current(version,ct) || !scopes.Any(s=>s.Company.CompanyId==scope.Company.CompanyId && s.Export)) return;
            try { productReportFolder=await WriteProductReportsAsync(plan,result,file,scope.Company.Name,actor.UserId,ct); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {Say("Product import committed. The report files could not be written.");}
        },isSubmission:true);
    }

    private static async Task<string> WriteProductReportsAsync(ProductImportPreview plan,ProductImportExecution result,
        ImportSourceInfo file,string companyName,Guid actor,CancellationToken ct)
    {
        var now=DateTimeOffset.UtcNow;
        var stamp=now.ToLocalTime().ToString("yyyyMMdd_HHmmss",CultureInfo.InvariantCulture);
        var companyCode=string.Concat(plan.CompanyCode.Select(c=>char.IsAsciiLetterOrDigit(c)?c:'_'));
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"ImportReports",
            "ProductItemMaster",companyCode,stamp+"_"+result.OperationId.ToString("N"));
        Directory.CreateDirectory(folder);
        Task Save(string kind,IEnumerable<string> rows)=>SaveCsvAsync(Path.Combine(folder,
            $"Product_Import_{kind}_{companyCode}_{stamp}.csv"),rows.ToArray(),ct);
        var source=plan.Proposals.GroupBy(x=>x.Source.Code).ToDictionary(x=>x.Key,x=>new Queue<ProductImportProposal>(x));
        var good=new List<string>{"Item code,Name,Product ID,Outcome,HSN,Unit,Source GST,Effective from,Sale price,Purchase price,Source rows,Optional omissions,Master references,Actor,Timestamp,Operation"};
        var bad=new List<string>{"Item code,Name,Outcome,Reason,Source rows,Operation"};
        var masters=new List<(ProductImportMasterReference Master,string Code)>();
        foreach(var item in result.Outcomes)
        {
            var original=source[item.Code].Dequeue();
            var row=original.Source;
            if(item.Outcome is "Inserted" or "Updated" or "Unchanged")
            {
                good.Add(ImportReportLine(row.Code,row.Name,item.ProductId?.ToString(),item.Outcome,original.Draft?.Hsn,
                    original.Draft?.BaseUnit,row.GstRate?.ToString(CultureInfo.InvariantCulture),
                    row.GstEffectiveFrom?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    original.Draft?.SalesRate?.ToString(CultureInfo.InvariantCulture),
                    original.Draft?.PurchaseRate?.ToString(CultureInfo.InvariantCulture),string.Join(";",row.Rows),
                    string.Join("; ",row.Omissions),string.Join("; ",item.Masters.Select(m=>m.Type+" "+m.Id)),
                    actor.ToString(),now.ToString("O"),result.OperationId.ToString()));
                masters.AddRange(item.Masters.Select(m=>(m,row.Code)));
            }
            else bad.Add(ImportReportLine(row.Code,row.Name,item.Outcome,item.Reason,string.Join(";",row.Rows),result.OperationId.ToString()));
        }
        await Save("Success",good);
        await Save("Failure",bad);
        await Save("Master_Creation",masters.GroupBy(x=>(x.Master.Type,x.Master.Code,x.Master.Id))
            .Select(g=>ImportReportLine(g.Key.Type,g.Key.Code,g.Key.Id.ToString(),g.Any(x=>x.Master.Created)?"Created":"Reused",
                string.Join(";",g.Select(x=>x.Code).Distinct()),result.OperationId.ToString()))
            .Prepend("Master type,Code,Master ID,Outcome,Linked item codes,Operation"));
        await Save("Summary",new[]{"Metric,Value",ImportReportLine("Company",companyName),ImportReportLine("Workbook",file.FileName),
            ImportReportLine("SHA-256",file.Sha256),ImportReportLine("Products before",plan.ProductCount.ToString()),
            ImportReportLine("Identities",result.Outcomes.Count.ToString()),ImportReportLine("Verified backup",result.Backup)}
            .Concat(result.Outcomes.GroupBy(x=>x.Outcome).Select(g=>ImportReportLine(g.Key,g.Count().ToString()))));
        return folder;
    }
}
