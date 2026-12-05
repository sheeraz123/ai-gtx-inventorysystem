using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using GTS.Billing.Application;
using Report = GTS.Billing.Printing.OutstandingAgeingReportRenderer;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private readonly List<(TextBlock Amount, TextBlock Detail)> dashboardCards = [];
    private readonly List<(Button Button, TabItem Target)> dashboardLinks = [];
    private TextBlock dashboardScope = null!, dashboardWarning = null!, dashboardActivityTitle = null!, dashboardActivityState = null!;
    private NoticeBanner dashboardNotice = null!;
    private StackPanel dashboardDetails = null!, dashboardAgeing = null!;
    private DataGrid dashboardActivity = null!;
    private CancellationTokenSource? dashboardRequest;
    private CustomerLedgerDashboard? dashboardData;
    private int dashboardRevision;

    private bool MayViewDashboard => access.CanNavigate("customer-ledger") && access.Allows("CustomerLedger.View") &&
        access.Allows("CustomerLedger.ViewFinancials");

    private void InitializeDashboard()
    {
        var layout = new Grid { Margin = new Thickness(8) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        DashboardTab.Content = layout;

        var header = new StackPanel();
        layout.Children.Add(header);
        var title = new DockPanel();
        header.Children.Add(title);
        var refresh = new Button { Content = "Refresh", Padding = new Thickness(9, 2, 9, 2), Margin = new Thickness(6, 0, 0, 0) };
        refresh.Click += async (_, _) => await RefreshDashboardAsync();
        DockPanel.SetDock(refresh, Dock.Right);
        title.Children.Add(refresh);
        dashboardScope = DashboardText("");
        title.Children.Add(dashboardScope);
        dashboardNotice = new NoticeBanner();
        header.Children.Add(dashboardNotice);
        dashboardWarning = DashboardText("");
        dashboardWarning.FontWeight = FontWeights.SemiBold;
        dashboardWarning.Margin = new Thickness(0, 2, 0, 3);
        header.Children.Add(dashboardWarning);

        var summary = new StackPanel();
        var scroll = new ScrollViewer { Content = summary, MaxHeight = 145,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(scroll, "Dashboard cards, financial details and ageing");
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        // Scroll expanded summaries without reducing the activity viewport to zero.
        layout.SizeChanged += (_, _) => LimitSummary();
        header.SizeChanged += (_, _) => LimitSummary();
        void LimitSummary() => scroll.MaxHeight = Math.Max(0, (layout.ActualHeight - header.ActualHeight) * 0.52);

        var cards = new UniformGrid { Columns = 2 };
        scroll.SizeChanged+=(_,_)=>cards.Columns=scroll.ActualWidth>=1020?6:scroll.ActualWidth>=670?3:2;
        summary.Children.Add(cards);
        foreach (var label in new[] { "Invoice receivables", "Overdue receivables", "Today's gross recognized receipts",
            "Pending incoming cheques", "Unallocated receipt advance", "Net customer ledger position" })
        {
            var content = new StackPanel();
            var amount = new TextBlock { Style = (Style)FindResource("LedgerSummaryValue"),
                FontSize = 15, Margin = new Thickness(0, 2, 0, 0) };
            var detail = DashboardText("");
            content.Children.Add(DashboardText(label));
            content.Children.Add(amount);
            content.Children.Add(detail);
            dashboardCards.Add((amount, detail));
            cards.Children.Add(new Border { Style = (Style)FindResource("LedgerSummaryCard"),
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 6, 6), Child = content });
        }
        var navigation = new WrapPanel { Margin = new Thickness(0, 3, 0, 2) };
        summary.Children.Add(navigation);
        AddLink("Outstanding and Ageing", OutstandingTab, CustomerLedgerAction.Outstanding);
        AddLink("Customer Receipts", ReceiptTab, CustomerLedgerAction.ReceiptDrafts);
        AddLink("Incoming Cheques", ChequeTab, CustomerLedgerAction.Cheques);
        AddLink("Ledger Statement", StatementTab, CustomerLedgerAction.Statement);
        AddLink("Receipt History", ReceiptHistoryTab, CustomerLedgerAction.ReceiptHistory);
        AddLink("Refund and Adjustment History", FinancialHistoryTab, CustomerLedgerAction.FinancialHistory);

        dashboardDetails = new StackPanel();
        dashboardAgeing = new StackPanel();
        summary.Children.Add(new Expander { Header = "Financial details", Content = dashboardDetails });
        summary.Children.Add(new Expander { Header = "Outstanding ageing overview", Content = dashboardAgeing, IsExpanded = true });

        var activityRegion = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        activityRegion.RowDefinitions.Add(new() { Height = GridLength.Auto });
        activityRegion.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(activityRegion, 2);
        layout.Children.Add(activityRegion);
        var heading = new StackPanel();
        activityRegion.Children.Add(heading);
        dashboardActivityTitle = new TextBlock { Text = "Recent financial activity", FontSize = 15, FontWeight = FontWeights.SemiBold };
        dashboardActivityState = DashboardText("");
        heading.Children.Add(dashboardActivityTitle);
        heading.Children.Add(dashboardActivityState);
        dashboardActivity = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserSortColumns = false, EnableColumnVirtualization = true, EnableRowVirtualization = true };
        dashboardActivity.SetResourceReference(StyleProperty,"BillingGrid");
        AutomationProperties.SetName(dashboardActivity, "Recent ledger movements");
        VirtualizingPanel.SetVirtualizationMode(dashboardActivity, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(dashboardActivity, true);
        ScrollViewer.SetVerticalScrollBarVisibility(dashboardActivity, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(dashboardActivity, ScrollBarVisibility.Auto);
        foreach (var (label, field, width) in new (string, string, double)[] {
            ("Customer",nameof(DashboardActivityRow.Customer),180), ("Movement",nameof(DashboardActivityRow.Movement),185),
            ("Official reference",nameof(DashboardActivityRow.Reference),145), ("Effective date",nameof(DashboardActivityRow.Effective),105),
            ("Posted (UTC)",nameof(DashboardActivityRow.Posted),160), ("Debit",nameof(DashboardActivityRow.Debit),105),
            ("Credit",nameof(DashboardActivityRow.Credit),105) })
            dashboardActivity.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(field),
                Width = field == nameof(DashboardActivityRow.Customer) ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width),
                MinWidth = field == nameof(DashboardActivityRow.Customer) ? width : 80 });
        Grid.SetRow(dashboardActivity, 1);
        activityRegion.Children.Add(dashboardActivity);
        ClearDashboard();

        void AddLink(string label, TabItem target, CustomerLedgerAction action)
        {
            var button = new Button { Content = label, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 5, 3) };
            button.Click += (_, _) => NavigateFromDashboard(action, target);
            dashboardLinks.Add((button, target));
            navigation.Children.Add(button);
        }
    }

    private static TextBlock DashboardText(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };

    private void ApplyDashboardLinks()
    {
        foreach (var (button, target) in dashboardLinks)
            button.Visibility = MayViewDashboard && target.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DashboardCustomerChanged()
    {
        ClearDashboard();
        LoadDashboardOnEntry();
    }

    private void LoadDashboardOnEntry()
    {
        if (dashboardNotice is not null && open && MayViewDashboard && Sections.SelectedItem == DashboardTab &&
            dashboardRequest is null && dashboardData is null)
            _ = RefreshDashboardAsync();
    }

    private void ClearDashboard()
    {
        if (dashboardNotice is null) return;
        dashboardRevision++;
        var previous = dashboardRequest;
        dashboardRequest = null;
        previous?.Cancel();
        dashboardData = null;
        dashboardScope.Text = "All invoice origin years. Use the Customer selector above to narrow the dashboard.";
        dashboardWarning.Text = "";
        dashboardWarning.Visibility = Visibility.Collapsed;
        dashboardNotice.Text = "";
        dashboardActivity.ItemsSource = null;
        dashboardActivityTitle.Text = "Recent financial activity";
        dashboardActivityState.Text = "";
        dashboardDetails.Children.Clear();
        dashboardAgeing.Children.Clear();
        foreach (var (amount, detail) in dashboardCards)
        {
            amount.Text = "—";
            detail.Text = "";
        }
    }

    private async Task RefreshDashboardAsync()
    {
        if (!open || Sections.SelectedItem != DashboardTab) return;
        ClearDashboard();
        if (!MayViewDashboard || access.CurrentCompanyId is not Guid company)
        {
            dashboardNotice.Text = "You do not have permission to view the Customer Ledger Dashboard.";
            return;
        }
        if (service is not { } ledger)
        {
            dashboardNotice.Text = "The dashboard service is unavailable.";
            return;
        }
        dashboardNotice.Text = "Loading customer ledger dashboard…";
        var customer = selected?.Id;
        var revision = dashboardRevision;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        dashboardRequest = cancellation;
        bool Current() => open && Sections.SelectedItem == DashboardTab && revision == dashboardRevision &&
            access.CurrentCompanyId == company && selected?.Id == customer && MayViewDashboard;
        try
        {
            var result = await Task.Run(() => ledger.ExecuteAsync(new(company, CustomerLedgerAction.Dashboard, CustomerId:customer),
                cancellation.Token), cancellation.Token);
            if (!Current()) return;
            if (result.Dashboard is { } data && data.Context.CompanyId == company && data.Context.CustomerId == customer)
                ShowDashboard(data);
            else dashboardNotice.Text = result.Outcome switch
            {
                CompanyOutcome.Forbidden => "You do not have permission to view this dashboard.",
                CompanyOutcome.SessionRequired => "Sign in to view the dashboard.",
                CompanyOutcome.NotFound => "The selected customer is unavailable in the active company.",
                _ => "The dashboard could not retrieve financial data. Refresh to try again."
            };
        }
        catch (OperationCanceledException) { if (Current()) dashboardNotice.Text = ""; }
        finally { if (ReferenceEquals(dashboardRequest, cancellation)) dashboardRequest = null; }
    }

    private void ShowDashboard(CustomerLedgerDashboard data)
    {
        dashboardData = data;
        var context = data.Context;
        var receivables = data.Receivables;
        var incoming = data.Incoming;
        var pending = data.PendingCheques;
        var advance = data.Advance;
        var position = data.LedgerPosition;
        dashboardScope.Text = $"{context.CompanyName}  •  Business date {context.BusinessDate:dd MMM yyyy}  •  {context.CustomerScope}  •  {context.BalanceScope}\n" +
            $"Last observed {context.ObservedUtc:u}. {context.EffectiveDateNote}";
        dashboardNotice.Text = "";
        var warnings = new List<string>();
        if (receivables.AffectedCustomers > 0 || !receivables.CompleteInvoiceMinor.HasValue)
            warnings.Add($"Incomplete financial history. {receivables.AffectedCustomers:N0} affected customers and {receivables.AffectedInvoices:N0} affected invoices. Known amounts cover reconciled records.");
        var unknownDue = receivables.Ageing.KnownInvoiceCounts[AgeingBucket.UnknownDueDate];
        if (unknownDue > 0) warnings.Add($"{unknownDue:N0} known open invoices have unknown due dates. Complete overdue is unavailable.");
        if (incoming.UnresolvedMovements > 0)
            warnings.Add($"{incoming.UnresolvedMovements:N0} incoming movements could not be reconciled. Daily net movement is unavailable.");
        dashboardWarning.Text = string.Join(" ", warnings);
        dashboardWarning.Visibility = warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        Card(0, DashboardAmount(receivables.CompleteInvoiceMinor, receivables.Ageing.KnownInvoiceMinor),
            $"{receivables.KnownOpenInvoices:N0} known open invoices");
        Card(1, DashboardAmount(receivables.CompleteOverdueMinor, receivables.Ageing.Overdue),
            $"{receivables.KnownOverdueInvoices:N0} known overdue invoices");
        Card(2, DashboardAmount(incoming.GrossRecognizedMinor, incoming.KnownGrossRecognizedMinor),
            $"{incoming.KnownRecognitionLines:N0} known recognition lines · {incoming.KnownReceiptDocuments:N0} receipt documents\n" +
            (incoming.GrossRecognizedMinor == 0 ? "No recognized incoming receipts effective today." : "Effective today"));
        Card(3, Report.Money(pending.FaceAmountMinor), pending.InstrumentCount == 0 ? "No pending incoming cheques." :
            $"{pending.InstrumentCount:N0} pending instruments · Face amount awaiting clearance");
        Card(4, DashboardAmount(advance.UnallocatedMinor, advance.KnownUnallocatedMinor),
            $"Historical position as of {context.EffectiveCutoff:dd MMM yyyy}");
        Card(5, DashboardAmount(position.CompleteNetMinor, position.KnownNetMinor, signed:true),
            $"{position.AffectedCustomers:N0} customers with unavailable balances");

        dashboardDetails.Children.Add(DashboardText(context.ReceiptScope));
        AddDetail("Receipt reversals effective today", DashboardAmount(incoming.ReversalMinor, incoming.KnownReversalMinor));
        AddDetail("Cleared-cheque returns effective today", DashboardAmount(incoming.ChequeReturnMinor, incoming.KnownChequeReturnMinor));
        AddDetail("Net incoming movement today", Report.Money(incoming.NetIncomingMinor));
        AddDetail("Historical unallocated receipt advance", DashboardAmount(advance.UnallocatedMinor, advance.KnownUnallocatedMinor));
        AddDetail("Current refundable availability", Report.Money(advance.CurrentRefundableMinor));
        AddDetail("Current refund encumbrances", Report.Money(advance.CurrentEncumbranceMinor));
        AddDetail("Customer debit balances", DashboardAmount(position.CompleteDebitMinor, position.KnownDebitMinor));
        AddDetail("Customer credit balances", DashboardAmount(position.CompleteCreditMinor, position.KnownCreditMinor));
        AddDetail("Net customer ledger position", DashboardAmount(position.CompleteNetMinor, position.KnownNetMinor, signed:true));

        var ageing = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        ageing.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        ageing.ColumnDefinitions.Add(new());
        ageing.ColumnDefinitions.Add(new());
        dashboardAgeing.Children.Add(ageing);
        AgeingRow("Ageing category", "Known outstanding", "Known invoices", true);
        foreach (var bucket in Enum.GetValues<AgeingBucket>())
            AgeingRow(Report.Bucket(bucket), Report.Money(receivables.Ageing.Buckets[bucket]),
                receivables.Ageing.KnownInvoiceCounts[bucket].ToString("N0"));
        dashboardAgeing.Children.Add(DashboardText($"Due today: {Report.Money(receivables.Ageing.DueToday)} in the 0–30 day bucket, excluded from overdue."));

        dashboardActivityTitle.Text = data.ActivityPermissionLimited ? "Recent activity you can view" : "Recent financial activity";
        dashboardActivityState.Text = data.RecentActivity.Count == 0
            ? data.ActivityPermissionLimited ? "No authorized recent movements to display." : "No recognized ledger movements in this scope."
            : $"{data.RecentActivity.Count:N0} ledger movements · {context.ActivityOrder}";
        dashboardActivity.ItemsSource = data.RecentActivity.Select(x => new DashboardActivityRow(
            x.CustomerName, MovementLabel(x), x.OfficialReference ?? "—", x.EffectiveDate.ToString("dd MMM yyyy"),
            x.PostedUtc.ToString("u"), x.DebitMinor == 0 ? "—" : Report.Money(x.DebitMinor),
            x.CreditMinor == 0 ? "—" : Report.Money(x.CreditMinor))).ToArray();

        void Card(int index, string amount, string detail)
        {
            dashboardCards[index].Amount.Text = amount;
            dashboardCards[index].Detail.Text = detail;
        }
        void AddDetail(string label, string value) => dashboardDetails.Children.Add(DashboardText(label + "  •  " + value));
        void AgeingRow(string name, string amount, string count, bool heading = false)
        {
            var row = ageing.RowDefinitions.Count;
            ageing.RowDefinitions.Add(new() { Height = GridLength.Auto });
            string[] values = [name, amount, count];
            for (var column = 0; column < values.Length; column++)
            {
                var cell = DashboardText(values[column]);
                if (heading) cell.FontWeight = FontWeights.SemiBold;
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                ageing.Children.Add(cell);
            }
        }
    }

    private static string DashboardAmount(long? complete, long known, bool signed = false) => complete.HasValue
        ? signed ? Report.Signed(complete) : Report.Money(complete)
        : "Unavailable\nKnown: " + (signed ? Report.Signed(known) : Report.Money(known));

    private void NavigateFromDashboard(CustomerLedgerAction action, TabItem target)
    {
        if (!open || busy || Sections.SelectedItem != DashboardTab || !MayViewDashboard || target.Visibility != Visibility.Visible) return;
        if (dashboardData?.Context.EffectiveCutoff is DateOnly cutoff)
        {
            var date = cutoff.ToDateTime(TimeOnly.MinValue);
            switch (action)
            {
                case CustomerLedgerAction.Outstanding: outstandingDate.SelectedDate = date; break;
                case CustomerLedgerAction.ReceiptHistory:
                    if (historyAsOf.SelectedDate != date)
                    {
                        historyAsOf.SelectedDate = date;
                        ClearReceiptHistory();
                    }
                    break;
                case CustomerLedgerAction.FinancialHistory:
                    if (financialAsOf.SelectedDate != date)
                    {
                        financialAsOf.SelectedDate = date;
                        ClearFinancialHistory();
                    }
                    break;
                case CustomerLedgerAction.Statement:
                    if (Year.SelectedItem is CustomerLedgerOption { Start: DateOnly start, End: DateOnly end } &&
                        cutoff >= start && cutoff <= end && (DateValue(FromDate) is not DateOnly from || from <= cutoff) &&
                        AsOf.SelectedDate != date)
                    {
                        AsOf.SelectedDate = date;
                        DisplayLedgerLines(StatementGrid, StatementSource, null);
                        ShowTotals(null);
                    }
                    break;
            }
        }
        SelectSection(action);
    }

    private static string MovementLabel(DashboardMovement movement) => movement.Source switch
    {
        "Invoice" => "Invoice recognition", "InvoiceReversal" => "Invoice cancellation",
        "Opening" => "Opening balance", "OpeningReversal" => "Opening correction",
        "ReceiptPayment" => "Receipt recognition", "ReceiptPaymentReversal" => "Receipt reversal",
        "ChequeClearance" => "Incoming cheque clearance", "ChequeReturn" => "Cleared cheque return",
        "RefundPayment" => "Advance refund recognition", "RefundPaymentReversal" => "Refund reversal",
        "RefundPaymentCancellation" => "Scheduled refund offset",
        "DebitAdjustment" => "Debit adjustment", "CreditAdjustment" => "Credit adjustment",
        "DebitAdjustmentReversal" => "Debit adjustment reversal", "CreditAdjustmentReversal" => "Credit adjustment reversal",
        _ => "Ledger movement"
    };

    private sealed record DashboardActivityRow(string Customer, string Movement, string Reference, string Effective,
        string Posted, string Debit, string Credit);
}
