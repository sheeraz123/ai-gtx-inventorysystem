using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

internal sealed class FinancialYearClosingWindow : Window
{
    private const int PageSize = 50;
    private readonly Guid company;
    private readonly string companyCaption;
    private readonly Guid yearId;
    private readonly Func<NumberingRequest, Task<NumberingResult>> send;
    private readonly Func<NumberingRequest?> pending;
    private readonly Action<NumberingRequest?> setPending;
    private readonly bool mayClose, mayReopen;
    private readonly TextBlock scope = Text(), notice = Text(), summary = Text(), historySummary = Text(), snapshotSummary = Text();
    private readonly CheckBox acknowledge = new() { Content = "I acknowledge all warnings in this readiness review." };
    private readonly DataGrid preview = Table(), history = Table(), positions = Table();
    private readonly TabControl tabs = new();
    private readonly TextBox reason = new() { MaxLength = 500, MinWidth = 230 };
    private readonly Button close = Button("Close year"), reopen = Button("Reopen year"), retry = Button("Recover submitted result");
    private readonly Button historyPrevious = Button("Previous"), historyNext = Button("Next"),
        positionsPrevious = Button("Previous"), positionsNext = Button("Next");
    private ClosingReadiness? readiness;
    private ClosingHistoryPage? historyPage;
    private ClosingPositionsPage? positionsPage;
    private ClosingHistoryEntry? revision;
    private int historyOffset, positionsOffset;
    private bool busy, valid = true;
    internal bool Changed { get; private set; }

    internal FinancialYearClosingWindow(Guid company, string companyCaption, NumberingEntry year, bool mayClose, bool mayReopen,
        Func<NumberingRequest, Task<NumberingResult>> send, Func<NumberingRequest?> pending, Action<NumberingRequest?> setPending)
    {
        this.company = company;
        this.companyCaption = companyCaption;
        yearId = year.Id;
        this.mayClose = mayClose;
        this.mayReopen = mayReopen;
        this.send = send;
        this.pending = pending;
        this.setPending = setPending;
        Title = "Financial Year Master — Closing and History";
        Owner = System.Windows.Application.Current.MainWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(1120, SystemParameters.WorkArea.Width);
        Height = Math.Min(760, SystemParameters.WorkArea.Height);
        MinWidth = 580;
        MinHeight = 410;
        SetResourceReference(BackgroundProperty, "Palette.Surface");
        var root = new DockPanel { Margin = new Thickness(14) };
        Content = root;
        scope.FontSize = 17;
        scope.FontWeight = FontWeights.SemiBold;
        scope.Text = $"{companyCaption}  •  {year.Code}  •  {year.Start:d} – {year.End:d}  •  " +
            $"{(year.Open ? "Open" : "Closed")}  •  {(year.IsCurrent ? "Current year" : "Not current")}";
        DockPanel.SetDock(scope, Dock.Top);
        root.Children.Add(scope);
        DockPanel.SetDock(notice, Dock.Top);
        notice.SetResourceReference(TextBlock.ForegroundProperty, "Palette.InvoiceAccent");
        root.Children.Add(notice);
        var actions = new WrapPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var reasonLabel = new Label { Content = "Reopening _reason", Target = reason };
        AutomationProperties.SetName(reason, "Reopening reason");
        var dismiss = Button("Done");
        dismiss.IsCancel = true;
        var refresh = Button("Refresh readiness and history");
        foreach (var element in new UIElement[] { refresh, close, reasonLabel, reason, reopen, retry, dismiss })
            actions.Children.Add(element);
        root.Children.Add(tabs);
        var readinessPanel = new DockPanel { Margin = new Thickness(6) };
        var top = new StackPanel();
        top.Children.Add(new ScrollViewer { Content = summary, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        top.Children.Add(acknowledge);
        var findings = new TabControl { Height = 130, Margin = new Thickness(0, 6, 0, 8) };
        top.Children.Add(findings);
        DockPanel.SetDock(top, Dock.Top);
        readinessPanel.Children.Add(top);
        readinessPanel.Children.Add(preview);
        tabs.Items.Add(new TabItem { Header = "Closing readiness", Content = readinessPanel });
        foreach (var kind in Enum.GetValues<ClosingConditionKind>())
            findings.Items.Add(new TabItem { Header = kind switch
            {
                ClosingConditionKind.Blocker => "Mandatory blockers",
                ClosingConditionKind.Warning => "Warnings",
                ClosingConditionKind.Information => "Information",
                _ => "Carry forward"
            }, Content = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = FindingTemplate() } });
        var historyPanel = new Grid { Margin = new Thickness(6) };
        historyPanel.RowDefinitions.Add(new RowDefinition());
        historyPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        historyPanel.RowDefinitions.Add(new RowDefinition());
        var historyBlock = PagePanel(historySummary, history, historyPrevious, historyNext);
        var detailsBlock = PagePanel(snapshotSummary, positions, positionsPrevious, positionsNext);
        historyPanel.Children.Add(historyBlock);
        var splitter = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetRow(splitter, 1);
        historyPanel.Children.Add(splitter);
        Grid.SetRow(detailsBlock, 2);
        historyPanel.Children.Add(detailsBlock);
        tabs.Items.Add(new TabItem { Header = "Immutable closing history", Content = historyPanel });

        refresh.Click += async (_, _) => await RunAsync(RefreshAsync);
        close.Click += async (_, _) => await RunAsync(ConfirmCloseAsync);
        reopen.Click += async (_, _) => await RunAsync(ConfirmReopenAsync);
        retry.Click += async (_, _) => await RunAsync(async () => { if (pending() is { } request) await SubmitAsync(request); });
        historyPrevious.Click += async (_, _) => await RunAsync(() => LoadHistoryAsync(historyOffset - PageSize));
        historyNext.Click += async (_, _) => await RunAsync(() => LoadHistoryAsync(historyOffset + PageSize));
        positionsPrevious.Click += async (_, _) => await RunAsync(() => LoadPositionsAsync(positionsOffset - PageSize));
        positionsNext.Click += async (_, _) => await RunAsync(() => LoadPositionsAsync(positionsOffset + PageSize));
        history.SelectionChanged += async (_, _) =>
        {
            if (busy || !valid) return;
            revision = (history.SelectedItem as HistoryRow)?.Entry;
            await RunAsync(() => LoadPositionsAsync(0));
        };
        acknowledge.Checked += (_, _) => UpdateActions();
        acknowledge.Unchecked += (_, _) => UpdateActions();
        reason.TextChanged += (_, _) => UpdateActions();
        Closing += (_, e) => { if (busy && valid) e.Cancel = true; };
        Closed += (_, _) => DropScope();
        Loaded += async (_, _) => await RunAsync(RefreshAsync);
        UpdateActions();

        void ShowFindings(ClosingReadiness? data)
        {
            foreach (var kind in Enum.GetValues<ClosingConditionKind>())
            {
                var list = (ListBox)((TabItem)findings.Items[(int)kind]).Content;
                list.ItemsSource = data?.Conditions.Where(x => x.Kind == kind).Select(x =>
                {
                    var customer = data.KnownPositions.FirstOrDefault(p => p.CustomerId == x.CustomerId);
                    return string.Join(" · ", new[] { Describe(x), customer is null ? null : $"{customer.Code} — {customer.Name}",
                        x.Reference ?? x.SourceId?.ToString() }.Where(v => !string.IsNullOrWhiteSpace(v)));
                }).ToArray();
            }
        }
        renderFindings = ShowFindings;
    }

    private readonly Action<ClosingReadiness?> renderFindings;

    internal void InvalidateScope()
    {
        if (!valid) return;
        DropScope();
        Close();
    }

    private void DropScope()
    {
        valid = false;
        readiness = null;
        historyPage = null;
        positionsPage = null;
        revision = null;
        preview.ItemsSource = history.ItemsSource = positions.ItemsSource = null;
        scope.Text = notice.Text = summary.Text = historySummary.Text = snapshotSummary.Text = reason.Text = "";
        renderFindings(null);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (!valid || busy) return;
        busy = true;
        notice.Text = "Loading…";
        UpdateActions();
        try { await action(); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            if (valid) notice.Text = pending() is null ? "Closing information is unavailable." : Uncertain;
        }
        finally
        {
            busy = false;
            if (valid) UpdateActions();
        }
    }

    private async Task RefreshAsync()
    {
        readiness = null;
        acknowledge.IsChecked = false;
        preview.ItemsSource = null;
        renderFindings(null);
        summary.Text = "Readiness is unavailable.";
        history.ItemsSource = positions.ItemsSource = null;
        historyPage = null;
        positionsPage = null;
        revision = null;
        historySummary.Text = snapshotSummary.Text = "";
        var result = await send(new(NumberingMaster.Years, NumberingAction.ClosingReadiness, company, yearId, Closing: new(yearId)));
        if (!valid) return;
        if (result.Outcome != CompanyOutcome.Success || result.Readiness is not { } data || data.CompanyId != company || data.YearId != yearId)
        { ShowFailure(result); return; }
        readiness = data;
        var blockers = data.Conditions.Count(x => x.Kind == ClosingConditionKind.Blocker);
        scope.Text = $"{companyCaption}  •  {data.YearCode}  •  {data.Start:d} – {data.Cutoff:d}  •  " +
            $"{(data.IsOpen ? "Open" : "Closed")}  •  {(data.IsCurrent ? "Current year" : "Not current")}";
        summary.Text = $"{(blockers == 0 ? "Ready for formal review" : $"{blockers} mandatory closing blockers")}  •  {data.KnownPositions.Count} customers\n" +
            $"Closing cutoff {data.Cutoff:d}  •  Calculated through {data.PreviewThrough:d}  •  Business date {data.BusinessDate:d}  •  Observed {data.ObservedUtc:u}\n" +
            $"Known invoice receivables {Money(data.KnownInvoiceMinor)}  •  {FinancialSummary(data.Totals)}\n" +
            $"Current refundable {Money(data.CurrentRefundableMinor)}  •  Current refund commitments {Money(data.CurrentEncumbranceMinor)}";
        preview.ItemsSource = data.KnownPositions.Select(p => new
        {
            Customer = $"{p.Code} — {p.Name}", Balance = Balance(p.AuthoritativeBalanceMinor),
            Invoices = Money(p.CompleteInvoiceMinor), KnownInvoices = Money(p.KnownInvoiceMinor),
            Opening = Balance(p.OpeningMinor), Adjustments = Balance(p.AdjustmentMinor),
            ReceiptAdvance = Money(p.ReceiptAdvanceMinor), Difference = Balance(p.ReconciliationDifferenceMinor)
        }).ToArray();
        renderFindings(data);
        await LoadHistoryAsync(0);
    }

    private async Task LoadHistoryAsync(int offset)
    {
        historyPage = null;
        positionsPage = null;
        revision = null;
        history.ItemsSource = positions.ItemsSource = null;
        snapshotSummary.Text = "Select a formal close to inspect customer positions.";
        historySummary.Text = "";
        var result = await send(new(NumberingMaster.Years, NumberingAction.ClosingHistory, company, yearId,
            History: new(yearId, offset, PageSize)));
        if (!valid) return;
        if (result.Outcome != CompanyOutcome.Success || result.History is not { } data || data.YearId != yearId)
        { ShowFailure(result); return; }
        historyOffset = offset;
        historyPage = data;
        historySummary.Text = (data.AdministrativeOnly ? "Administrative-only closure" :
            data.AwaitingReclose ? "Reopened, awaiting formal close" : data.Status) + $"  •  {Page(data.TotalCount, offset)}";
        history.ItemsSource = data.Entries.Select(x => new HistoryRow(x)).ToArray();
        notice.Text = pending() is null ? "" : Uncertain;
    }

    private async Task LoadPositionsAsync(int offset)
    {
        positionsPage = null;
        positions.ItemsSource = null;
        snapshotSummary.Text = "Select a formal close to inspect customer positions.";
        if (revision is not { Kind: "Close" } selected) { notice.Text = ""; return; }
        var result = await send(new(NumberingMaster.Years, NumberingAction.ClosingPositions, company, yearId,
            Positions: new(yearId, selected.Id, offset, PageSize)));
        if (!valid) return;
        if (result.Outcome != CompanyOutcome.Success || result.Positions is not { } data ||
            data.YearId != yearId || data.OperationId != selected.Id) { ShowFailure(result); return; }
        positionsPage = data;
        positionsOffset = offset;
        snapshotSummary.Text = $"Revision {data.Revision}  •  {(data.Active ? "Active" : "Superseded")}  •  Cutoff {data.Cutoff:d}  •  {Page(data.TotalCount, offset)}\n" +
            FinancialSummary(data.Totals);
        positions.ItemsSource = data.Rows.Select(x => new
        {
            Customer = x.CustomerId, Balance = Balance(x.Balance), Invoices = Money(x.Invoices),
            Opening = Balance(x.Opening), Adjustments = Balance(x.Adjustments),
            ReceiptAdvance = Money(x.ReceiptAdvance), Difference = Balance(x.ReconciliationDifference)
        }).ToArray();
        notice.Text = pending() is null ? "" : Uncertain;
    }

    private async Task ConfirmCloseAsync()
    {
        if (readiness is not { } data || !CanClose()) return;
        if (MessageBox.Show(this, $"Formally close {companyCaption}, {data.YearCode}, through {data.Cutoff:d}?\n\n" +
            $"{FinancialSummary(data.Totals)}\nWarnings acknowledged: {data.Warnings.Count}.\n\n" +
            "New financial activity in this year will be blocked. Valid unpaid invoices, credit balances and receipt advances carry forward through the ledger. " +
            "Closing creates no synthetic openings or official financial documents.", Title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || !valid) { notice.Text = ""; return; }
        await SubmitAsync(new(NumberingMaster.Years, NumberingAction.Close, company, yearId, FormalClose:
            new(Guid.NewGuid(), yearId, data.YearVersion, data.Evidence, data.Warnings.Count == 0 ? [] : data.Warnings)));
    }

    private async Task ConfirmReopenAsync()
    {
        if (readiness is not { } data || !CanReopen()) return;
        var status = historyPage!.AdministrativeOnly ? "Administrative-only closure" :
            $"Active formal close{(historyPage.ActiveRevision is int number ? $" revision {number}" : "")}";
        if (MessageBox.Show(this, $"Reopen {companyCaption}, {data.YearCode}? {status}.\n\n" +
            "Reopen the newest closed year first. Earlier snapshots remain preserved, and a subsequent formal close creates a new revision. " +
            "The reopened year will not become the current year automatically.", Title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || !valid) { notice.Text = ""; return; }
        await SubmitAsync(new(NumberingMaster.Years, NumberingAction.Reopen, company, yearId,
            FormalReopen: new(Guid.NewGuid(), yearId, data.YearVersion, reason.Text.Trim())));
    }

    private async Task SubmitAsync(NumberingRequest request)
    {
        var recovering = pending() is not null;
        setPending(request);
        var result = await send(request);
        if (result.Outcome == CompanyOutcome.Success && result.Lifecycle is { } outcome)
        {
            setPending(null);
            Changed = true;
            if (!valid) return;
            reason.Clear();
            await RefreshAsync();
            if (valid && readiness is not null)
                notice.Text = $"Confirmed {outcome.Kind.ToLowerInvariant()} at {outcome.PostedUtc:u}.";
            return;
        }
        if (result.Outcome is CompanyOutcome.Unavailable or CompanyOutcome.SessionRequired ||
            recovering && result.Outcome == CompanyOutcome.Forbidden)
        {
            if (valid)
            {
                if (result.Outcome is CompanyOutcome.Forbidden or CompanyOutcome.SessionRequired) { InvalidateScope(); return; }
                notice.Text = Uncertain;
            }
            return;
        }
        setPending(null);
        if (!valid) return;
        await RefreshAsync();
        if (valid) ShowFailure(result);
    }

    private void ShowFailure(NumberingResult result)
    {
        if (result.Outcome is CompanyOutcome.Forbidden or CompanyOutcome.SessionRequired)
        {
            InvalidateScope();
            return;
        }
        notice.Text = result.Message ?? "Closing information is unavailable or has changed. Refresh and review again.";
    }

    private bool CanClose() => mayClose && pending() is null && readiness is { IsOpen: true, Totals: not null } data &&
        !data.Conditions.Any(x => x.Kind == ClosingConditionKind.Blocker) &&
        (data.Warnings.Count == 0 || acknowledge.IsChecked == true);
    private bool CanReopen() => mayReopen && pending() is null && readiness is { IsOpen: false } &&
        historyPage is { Status: "Closed" } && reason.Text.Trim().Length is > 0 and <= 500 &&
        !reason.Text.Trim().Any(char.IsControl);
    private void UpdateActions()
    {
        tabs.IsEnabled = !busy;
        close.IsEnabled = !busy && CanClose();
        reopen.IsEnabled = !busy && CanReopen();
        reason.IsEnabled = !busy && mayReopen && readiness is { IsOpen: false };
        retry.IsEnabled = !busy && pending() is { } request && (request.Action == NumberingAction.Close ? mayClose : mayReopen);
        acknowledge.IsEnabled = !busy && readiness?.Warnings.Count > 0;
        historyPrevious.IsEnabled = !busy && historyPage is not null && historyOffset > 0;
        historyNext.IsEnabled = !busy && historyPage?.TotalCount > historyOffset + PageSize;
        positionsPrevious.IsEnabled = !busy && positionsPage is not null && positionsOffset > 0;
        positionsNext.IsEnabled = !busy && positionsPage?.TotalCount > positionsOffset + PageSize;
    }

    private const string Uncertain = "The outcome is uncertain. Recover the submitted result using the same request before signing out or restarting.";
    private static string Page(int total, int offset) => total == 0 ? "No records" : $"{offset + 1}–{Math.Min(total, offset + PageSize)} of {total}";
    private static string Money(long? minor) => minor.HasValue ? (minor.Value / 100m).ToString("C2", CultureInfo.GetCultureInfo("en-IN")) : "Unavailable";
    private static string Balance(long? minor) => minor.HasValue
        ? $"{Math.Abs(minor.Value / 100m).ToString("C2", CultureInfo.GetCultureInfo("en-IN"))}{(minor < 0 ? " Cr" : minor > 0 ? " Dr" : "")}"
        : "Unavailable";
    private static string FinancialSummary(ClosingTotals? totals) => totals is null ? "Authoritative totals unavailable" :
        $"Ledger {Balance(totals.Balance)}  •  Debit {Money(totals.Debit)}  •  Credit {Money(totals.Credit)}  •  Invoices {Money(totals.Invoices)}\n" +
        $"Opening {Balance(totals.Opening)}  •  Adjustments {Balance(totals.Adjustments)}  •  Historical advance {Money(totals.ReceiptAdvance)}  •  Difference {Balance(totals.ReconciliationDifference)}";
    private static string Describe(ClosingCondition x) => x.Code switch
    {
        "Projection.MissingRecognition" => "An issued invoice has no recognized ledger entry.",
        "AmbiguousDependentReleaseOrder" => "The recorded event order cannot establish the required allocation releases, even if the original activity may have been valid.",
        _ when x.Code.StartsWith("Projection.", StringComparison.Ordinal) => "Financial reconciliation requires review. " + x.Message,
        _ => x.Message
    };
    private static TextBlock Text() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 4) };
    private static Button Button(string caption) => new() { Content = caption, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(3) };
    private static DataGrid Table() => new() { IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
        SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true, EnableColumnVirtualization = true };
    private static DataTemplate FindingTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetBinding(TextBlock.TextProperty, new Binding());
        return new DataTemplate { VisualTree = text };
    }
    private static DockPanel PagePanel(TextBlock description, DataGrid grid, Button previous, Button next)
    {
        var pane = new DockPanel();
        DockPanel.SetDock(description, Dock.Top);
        pane.Children.Add(description);
        var controls = new WrapPanel();
        controls.Children.Add(previous);
        controls.Children.Add(next);
        DockPanel.SetDock(controls, Dock.Bottom);
        pane.Children.Add(controls);
        pane.Children.Add(grid);
        return pane;
    }

    private sealed class HistoryRow(ClosingHistoryEntry entry)
    {
        internal ClosingHistoryEntry Entry => entry;
        public string Operation => entry.Kind == "Reopen" ? "Reopened" : entry.Active ? "Active close" : "Superseded close";
        public int? Revision => entry.Revision;
        public DateTime Utc => entry.PostedUtc;
        public DateOnly Cutoff => entry.Cutoff;
        public string Actor => entry.ActorName ?? entry.ActorId.ToString();
        public string LedgerBalance => Balance(entry.Totals?.Balance);
        public string Invoices => Money(entry.Totals?.Invoices);
        public int WarningsAcknowledged => entry.AcknowledgedWarnings.Count;
        public string? ReopeningReason => entry.ReopenReason;
    }
}
