using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GTS.Billing.Application;

namespace GTS.Billing.Printing;

public static class ReceiptDocumentRenderer
{
    public static FlowDocument Render(ReceiptHistoryDetail model,bool currentStatus)
    {
        var receipt=model.Header;
        var document=new FlowDocument {PageWidth=793.7,PageHeight=1122.5,PagePadding=new Thickness(42),
            ColumnWidth=double.PositiveInfinity,FontFamily=new FontFamily("Segoe UI"),FontSize=12};
        void Text(string text,bool bold=false,double size=12)
        {
            if(!string.IsNullOrWhiteSpace(text)) document.Blocks.Add(new Paragraph(new Run(text))
            {Margin=new Thickness(0,2,0,5),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal});
        }
        if(model.Logo is {Length:>0} logo)
        {
            using var stream=new MemoryStream(logo);
            var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            document.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Image
            {Source=bitmap,MaxWidth=130,MaxHeight=65,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left}));
        }
        Text(model.Company,true,21);
        Text(model.CompanyAddress);
        if(model.Registration.Length>0) Text($"GST registration {model.Registration}");
        Text(currentStatus?"Customer Payment Receipt — Current-status copy":"Customer Payment Receipt — Original",true,18);
        if(!model.FrozenIdentity) Text("Original identity snapshot unavailable. Names shown are current master values.");
        Text($"{receipt.Number}   ·   {receipt.Date:dd MMM yyyy}   ·   FY {receipt.Year}",true);
        Text($"Received from {receipt.Customer}"+(model.CustomerCode.Length>0?$" ({model.CustomerCode})":""));
        Text(model.CustomerAddress);
        var table=new Table {CellSpacing=0,Margin=new Thickness(0,10,0,8)};
        foreach(var width in new[]{110,120,235,100,125}) table.Columns.Add(new TableColumn{Width=new GridLength(width)});
        var rows=new TableRowGroup();
        table.RowGroups.Add(rows);
        static TableRow Row(bool heading,params string[] values)
        {
            var row=new TableRow {Background=heading?Brushes.AliceBlue:Brushes.White};
            foreach(var value in values)
                row.Cells.Add(new TableCell(new Paragraph(new Run(value)){Margin=new Thickness(3)})
                    {BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(.4),FontWeight=heading?FontWeights.SemiBold:FontWeights.Normal});
            return row;
        }
        rows.Rows.Add(Row(true,"Payment mode","Effective date","Instrument / reference","Amount","Original status"));
        foreach(var p in model.Payments)
            rows.Rows.Add(Row(false,p.Mode,p.EffectiveDate.ToString("dd MMM yyyy"),
                string.Join(" · ",new[]{p.Reference,p.Account,p.ChequeNumber}.Where(x=>x.Length>0)),
                $"₹{p.Amount:N2}",p.Mode=="Cheque"?"Pending clearance":p.EffectiveDate>receipt.Date?"Future-effective at receipt date":"Effective"));
        document.Blocks.Add(table);
        Text($"Original receipt total   ₹{receipt.Total:N2}",true,15);
        Text("Rupees "+IndianAmountWords.Format(receipt.Total));
        Text(model.Notes);
        if(currentStatus)
        {
            var a=receipt.Amounts;
            Text($"Financial status as of {model.AsOf:dd MMM yyyy}",true,15);
            Text($"Recognized ₹{a.Recognized:N2}   ·   Pending ₹{a.PendingCheque:N2}   ·   Future-effective ₹{a.Scheduled:N2}");
            Text($"Bounced or cancelled ₹{a.BouncedOrCancelled:N2}   ·   Returned ₹{a.Returned:N2}   ·   Reversed ₹{a.Reversed:N2}");
            Text($"Allocated ₹{a.Allocated:N2}   ·   Available advance ₹{a.Unallocated:N2}");
            foreach(var item in model.Timeline)
                Text($"{item.Date:dd MMM yyyy}   {item.Event}   {item.Reference}   ₹{item.Amount:N2}");
        }
        Text("Authorized signatory",true);
        return document;
    }
}
