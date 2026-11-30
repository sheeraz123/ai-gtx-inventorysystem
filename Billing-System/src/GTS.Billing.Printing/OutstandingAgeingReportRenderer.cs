using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using GTS.Billing.Application;

namespace GTS.Billing.Printing;

public static class OutstandingAgeingReportRenderer
{
    public const string Title = "Outstanding and Ageing";
    public const string EffectiveDateNote = "Uses effective dates and entries recorded to date. Later backdated entries may restate this report.";
    public const string ScopeNote = "The invoice-origin year narrows invoice amounts only. Ledger reconciliation uses all origin years for the included customers.";

    public static string Bucket(AgeingBucket bucket) => bucket switch
    {
        AgeingBucket.NotYetDue => "Not yet due",
        AgeingBucket.Days0To30 => "0–30 days",
        AgeingBucket.Days31To60 => "31–60 days",
        AgeingBucket.Days61To90 => "61–90 days",
        AgeingBucket.Days90Plus => "90+ days (91 onwards)",
        _ => "Unknown due date"
    };

    public static string Status(IReadOnlyList<OutstandingIssue> issues) => issues.Count == 0 ? "Reconciled" :
        string.Join("; ", issues.Select(issue => issue switch
        {
            OutstandingIssue.MissingRecognition => "Missing ledger recognition",
            OutstandingIssue.InvoiceLink => "Invoice identity or amount mismatch",
            OutstandingIssue.Cancellation => "Cancellation mismatch",
            OutstandingIssue.Allocation => "Allocation mismatch",
            OutstandingIssue.OpeningLink => "Opening correction mismatch",
            OutstandingIssue.AdjustmentLink => "Adjustment reversal mismatch",
            OutstandingIssue.ReceiptSource => "Receipt funding incomplete",
            OutstandingIssue.UnclassifiedLedgerSource => "Unclassified ledger source",
            _ => "Ledger difference"
        }));

    public static string ReportStatus(OutstandingReport report) => report.AffectedCustomers == 0 && report.AuthoritativeInvoiceMinor.HasValue
        ? "No reconciliation issues in this scope."
        : $"Reconciliation incomplete in all-origin history. Affected customers {report.AffectedCustomers:N0}, invoices {report.AffectedInvoices:N0}. Review the listed issues.";

    public static object Rupees(long? paise) => paise.HasValue ? paise.Value / 100m : "Unavailable";
    public static string Money(long? paise) => paise.HasValue ? $"₹{paise.Value / 100m:N2}" : "Unavailable";
    public static string Signed(long? paise) => paise is long value ? $"₹{Math.Abs(value / 100m):N2}" +
        (value > 0 ? " Dr" : value < 0 ? " Cr" : "") : "Unavailable";
    public static string Cell(object value) => value switch
    {
        decimal amount => $"₹{amount:N2}",
        DateOnly date => date.ToString("dd MMM yyyy", CultureInfo.CurrentCulture),
        DateTime timestamp => timestamp.ToString("u", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? ""
    };

    public static string[] Columns(OutstandingView view) => view switch
    {
        OutstandingView.Customers => ["Customer", "Code", "Known outstanding", "Complete outstanding", "Overdue", "Not yet due",
            "Due today", "Unknown due", "Historical advance", "Ledger balance", "Affected invoices", "Reconciliation"],
        OutstandingView.Invoices => ["Invoice", "Customer", "Invoice date", "Issued due date", "Origin FY", "Document value",
            "Recognized net of cancellation", "Net allocations", "Outstanding", "Days overdue", "Ageing", "Reconciliation"],
        _ => ["Ageing category", "Known outstanding", "Known open invoices"]
    };

    public static IEnumerable<object[]> Detail(OutstandingReport report) => report.Filter.View switch
    {
        OutstandingView.Customers => report.Customers.Select(x => new object[] {x.Name, x.Code, Rupees(x.KnownInvoiceMinor), Rupees(x.InvoiceMinor),
            Rupees(x.Ageing.Overdue), Rupees(x.Ageing.NotYetDue), Rupees(x.Ageing.DueToday), Rupees(x.Ageing.UnknownDueDate),
            Rupees(x.Measures.HistoricalAdvance), Signed(x.Measures.AuthoritativeBalance), x.AffectedInvoices, CustomerStatus(x)}),
        OutstandingView.Invoices => report.Invoices.Select(x => new object[] {x.Number ?? "Unavailable", x.Customer, x.InvoiceDate,
            (object?)x.DueDate ?? "Unknown", x.OriginYear ?? "Unavailable", Rupees(x.DocumentMinor), Rupees(x.RecognizedMinor),
            Rupees(x.NetAllocatedMinor), Rupees(x.OutstandingMinor), (object?)x.DaysOverdue ?? "Unknown", Bucket(x.Bucket),
            Status(x.Issues) + (x.DocumentValueUnavailable ? "; issued value unavailable" : "")}),
        _ => Enum.GetValues<AgeingBucket>().Select(x => new object[] {Bucket(x), Rupees(report.Ageing.Buckets[x]),
            report.Ageing.KnownInvoiceCounts[x]})
    };

    public static string CustomerStatus(OutstandingCustomer customer) => Status(customer.Issues) +
        (customer.UnclassifiedSources.Count == 0 ? "" : " (" + string.Join(", ", customer.UnclassifiedSources) + ")");

    public static IEnumerable<object[]> Reconciliation(OutstandingMeasures m)
    {
        yield return ["Posted opening debit", Rupees(m.OpeningDebit)];
        yield return ["Posted opening credit", Rupees(m.OpeningCredit)];
        yield return ["Net posted opening", Signed(m.NetOpening)];
        yield return ["Non-invoice adjustment debit", Rupees(m.AdjustmentDebit)];
        yield return ["Non-invoice adjustment credit", Rupees(m.AdjustmentCredit)];
        yield return ["Net non-invoice adjustment", Signed(m.NetAdjustment)];
        yield return ["Historical unallocated receipt advance", Rupees(m.HistoricalAdvance)];
        yield return ["Known historical receipt advance", Rupees(m.KnownHistoricalAdvance)];
        yield return ["All-origin ledger balance", Signed(m.AuthoritativeBalance)];
        yield return ["All-origin reconciliation bridge", Signed(m.AllOriginBridge)];
        yield return ["Reconciliation difference", Signed(m.BridgeDifference)];
        yield return ["Current operational refundable advance", Rupees(m.CurrentRefundableAdvance)];
        yield return ["Current refund encumbrances", Rupees(m.CurrentRefundEncumbrance)];
    }

    public static IEnumerable<object[]> Metadata(OutstandingReport report)
    {
        yield return ["Company", report.Context.CompanyName];
        yield return ["Effective as of", report.Context.AsOf];
        yield return ["Invoice-origin year", report.Context.OriginYearScope];
        yield return ["Customer filter", report.Context.CustomerScope];
        yield return ["Search", report.Filter.Search.Trim()];
        yield return ["Report view", report.Filter.View.ToString()];
        yield return ["Generated UTC", report.Context.ObservedUtc];
        yield return ["Current business date", report.Context.CurrentBusinessDate];
        yield return ["Reconciliation status", ReportStatus(report)];
        yield return ["Effective-date basis", EffectiveDateNote];
        yield return ["Scope", ScopeNote];
        yield return ["Known invoice receivables", Rupees(report.Ageing.KnownInvoiceMinor)];
        yield return ["Complete filtered invoice receivables", Rupees(report.AuthoritativeInvoiceMinor)];
        yield return ["Overdue known receivables", Rupees(report.Ageing.Overdue)];
        yield return ["Not-yet-due known receivables", Rupees(report.Ageing.NotYetDue)];
        yield return ["Due today", Rupees(report.Ageing.DueToday)];
        yield return ["Unknown due date", Rupees(report.Ageing.UnknownDueDate)];
        foreach (var row in Reconciliation(report.Measures)) yield return row;
    }

    public static FlowDocument Render(OutstandingReport report)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 10,
            ColumnWidth = double.PositiveInfinity, PagePadding = new Thickness(36, 26, 36, 54),
            PageWidth = 1122, PageHeight = 794
        };
        document.Blocks.Add(new Paragraph(new Run(Title)) { FontSize = 22, FontWeight = FontWeights.Bold });
        foreach (var data in Metadata(report))
            document.Blocks.Add(new Paragraph(new Run(Cell(data[0]) + "  •  " + Cell(data[1]))) { Margin = new Thickness(0, 1, 0, 1) });
        var columns = Columns(report.Filter.View);
        var pages = Detail(report).Chunk(16);
        if (report.TotalRows == 0)
            document.Blocks.Add(new Paragraph(new Run("No records match the selected report scope.")));
        foreach (var page in pages)
        {
            var table = new Table { BreakPageBefore = true, CellSpacing = 0 };
            foreach (var _ in columns) table.Columns.Add(new TableColumn());
            var group = new TableRowGroup();
            group.Rows.Add(Row(columns, true));
            foreach (var data in page) group.Rows.Add(Row(data, false));
            table.RowGroups.Add(group);
            document.Blocks.Add(table);
        }
        return document;
    }

    private static TableRow Row(IEnumerable<object> data, bool heading)
    {
        var row = new TableRow { Background = heading ? Brushes.AliceBlue : Brushes.White };
        foreach (var value in data)
            row.Cells.Add(new TableCell(new Paragraph(new Run(Cell(value))) { Margin = new Thickness(0) })
            {
                Padding = new Thickness(4), BorderBrush = Brushes.LightSteelBlue, BorderThickness = new Thickness(0, 0, 0, 0.5),
                FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal
            });
        return row;
    }
}
