using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace GTS.Billing.Printing;

public sealed class FinancialDocumentPaginator(DocumentPaginator inner,string reference) : DocumentPaginator
{
    public override bool IsPageCountValid=>inner.IsPageCountValid;
    public override int PageCount=>inner.PageCount;
    public override Size PageSize { get=>inner.PageSize; set=>inner.PageSize=value; }
    public override IDocumentPaginatorSource Source=>inner.Source;

    public override DocumentPage GetPage(int pageNumber)
    {
        var page=inner.GetPage(pageNumber);
        if(page==DocumentPage.Missing) return page;
        var root=new ContainerVisual();
        root.Children.Add(page.Visual);
        var footer=new DrawingVisual();
        using(var drawing=footer.RenderOpen())
        {
            var label=new FormattedText($"{reference}  ·  Page {pageNumber+1}",CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Brushes.DimGray,1);
            drawing.DrawText(label,new Point(42,page.Size.Height-38));
        }
        root.Children.Add(footer);
        return new DocumentPage(root,page.Size,page.BleedBox,page.ContentBox);
    }
}
