using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GTS.Billing.Application;

namespace GTS.Billing.Printing;

public static class RefundAdjustmentDocumentRenderer
{
    public static FlowDocument Render(FinancialHistoryDetail model,bool currentStatus,Guid? correctionId=null)
    {
        var identity=model.Identity??throw new InvalidOperationException("Posting-time document identity is unavailable.");
        using var snapshot=JsonDocument.Parse(identity.DocumentJson);
        var data=snapshot.RootElement;
        var row=model.Header;
        var document=new FlowDocument {PageWidth=793.7,PageHeight=1122.5,PagePadding=new Thickness(42,42,42,60),
            ColumnWidth=double.PositiveInfinity,FontFamily=new FontFamily("Segoe UI"),FontSize=12};
        void Text(string? text,bool bold=false,double size=12)
        {
            if(!string.IsNullOrWhiteSpace(text))
                document.Blocks.Add(new Paragraph(new Run(text)){Margin=new Thickness(0,2,0,7),
                    FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal});
        }
        if(identity.Logo is {Length:>0} logo)
        {
            using var stream=new MemoryStream(logo);
            var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            document.Blocks.Add(new BlockUIContainer(new Image{Source=bitmap,MaxWidth=130,MaxHeight=65,
                Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left}));
        }
        Text(identity.Company,true,23);
        if(identity.LegalName!=identity.Company) Text(identity.LegalName);
        Text(identity.CompanyAddress);
        Text(identity.Registration.Length==0?null:"GST registration "+identity.Registration);
        Text(correctionId.HasValue?"Reversal acknowledgement":row.Type,true,19);
        Text(correctionId.HasValue?"Internal financial correction":
            currentStatus?"Current Status Copy":"Original Posting Copy",true);
        Text(row.Type=="Advance Refund"?"Internal refund record. Payment statuses reflect recorded events.":
            "Internal non-GST financial adjustment.");
        Text($"{row.Number} · FY {row.Year} · {row.EffectiveDate:dd MMM yyyy}",true);
        Text($"{identity.Customer} ({identity.CustomerCode})",true);
        Text(identity.CustomerAddress);
        if(row.PostedUtc is DateTime posted) Text($"Posted {posted:u}");
        Text($"Original amount  ₹{row.Original:N2}",true);
        if(correctionId is Guid correction)
        {
            var e=model.Events.Single(x=>x.Id==correction);
            Text(e.Reference,true);
            Text($"{e.Kind} · ₹{e.AmountMinor/100m:N2} · {e.Date:dd MMM yyyy}");
            Text(e.OriginalId is Guid original?"Original entry "+original:null);
            Text(e.Kind=="CreditAdjustmentReversal"?"Ledger debit":e.Kind=="CancelFuture"
                ?$"Operational release. Scheduled debit offset by a credit effective {e.OffsetDate:dd MMM yyyy}.":"Ledger credit");
            Text(e.Reason);
            Text(e.Evidence is {Length:>0} evidence?"Evidence  "+evidence:null);
            Text($"Net effective amount as of {model.AsOf:dd MMM yyyy}  ₹{row.Net:N2}");
        }
        else
        {
            Text("Rupees "+IndianAmountWords.Format(row.Original));
            if(data.TryGetProperty("NonGstConfirmed",out var confirmed) && confirmed.ValueKind==JsonValueKind.True)
                Text("Non-GST treatment confirmed at posting.");
            foreach(var (label,key) in new[]{("Category","Category"),("Reason","Reason"),("Reference","ExternalReference"),
                ("Related invoice","InvoiceNumber"),("Notes","Remarks")})
                if(data.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String && value.GetString() is {Length:>0} text)
                    Text(label+"  "+text);
            if(data.TryGetProperty("Payments",out var payments))
            {
                Text("Payment lines at original posting",true,15);
                foreach(var p in payments.EnumerateArray())
                    Text($"{p.GetProperty("Mode").GetString()} · {p.GetProperty("EffectiveDate").GetString()} · "+
                        $"₹{p.GetProperty("AmountMinor").GetInt64()/100m:N2} · {p.GetProperty("Status").GetString()} · {p.GetProperty("Reference").GetString()}");
                if(data.TryGetProperty("Funding",out var funding))
                    foreach(var f in funding.EnumerateArray())
                        if(f.TryGetProperty("Reference",out var reference))
                            Text($"Receipt funding  {reference.GetString()} · ₹{f.GetProperty("AmountMinor").GetInt64()/100m:N2}");
            }
            if(currentStatus)
            {
                var a=row.Amounts;
                Text($"Financial status as of {model.AsOf:dd MMM yyyy} · {row.Status}",true,15);
                Text($"Gross ₹{a.Gross/100m:N2} · Reversed ₹{a.Reversed/100m:N2} · Net ₹{a.Net/100m:N2}");
                Text($"Pending ₹{a.Pending/100m:N2} · Scheduled ₹{a.Scheduled/100m:N2} · Released ₹{a.Released/100m:N2}");
                Text("Lifecycle includes later recorded events. The financial totals use the as-of date.");
                foreach(var e in model.Events)
                    Text($"{e.Date:dd MMM yyyy} · {e.Kind} · ₹{e.AmountMinor/100m:N2} · {e.Reference}"+
                        (e.OffsetDate is DateOnly offset?$" · Ledger date {offset:dd MMM yyyy}":""));
            }
        }
        Text("Authorized signatory",true);
        return document;
    }
}
