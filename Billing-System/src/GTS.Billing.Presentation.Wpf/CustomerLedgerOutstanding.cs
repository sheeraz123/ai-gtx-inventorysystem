using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using GTS.Billing.Application;
using GTS.Billing.Printing;
using Microsoft.Win32;
using Report = GTS.Billing.Printing.OutstandingAgeingReportRenderer;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private DatePicker outstandingDate = null!;
    private ComboBox outstandingYear = null!, outstandingView = null!, outstandingSort = null!, outstandingDirection = null!;
    private TextBox outstandingSearch = null!;
    private TextBlock outstandingStatus = null!, outstandingScope = null!;
    private StackPanel outstandingDetails = null!, outstandingBars = null!;
    private Expander outstandingChart = null!;
    private DataGrid outstandingGrid = null!;
    private Button outstandingPrevious = null!, outstandingNext = null!, outstandingOpen = null!;
    private readonly List<Button> outstandingOutputs = [];
    private readonly List<TextBlock> outstandingCards = [];
    private OutstandingReport? outstandingReport;
    private CancellationTokenSource? outstandingRequest;
    private int outstandingRevision;
    internal Func<Guid, Guid, Func<bool>, Task>? OpenOutstandingInvoice { get; set; }

    private void InitializeOutstanding()
    {
        var layout = new Grid { Margin = new Thickness(8) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        OutstandingTab.Content = layout;
        var header = new StackPanel();
        var headerScroll = new ScrollViewer { Content = header, MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(headerScroll, "Outstanding report filters and summary");
        layout.Children.Add(headerScroll);
        header.Children.Add(new TextBlock { Text = Report.Title, FontSize = 17, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "Use the Customer selector above to narrow the report. " + Report.EffectiveDateNote,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,2,0,3) });
        var filters = new WrapPanel();
        header.Children.Add(filters);
        outstandingDate = new DatePicker { SelectedDate = DateTime.Today, DisplayDateEnd = DateTime.Today, MinWidth = 125 };
        outstandingYear = new ComboBox { MinWidth = 165, DisplayMemberPath = "Label" };
        outstandingSearch = new TextBox { MinWidth = 180, MaxLength = 120 };
        outstandingView = new ComboBox { MinWidth = 140, ItemsSource = new[] { "Customer-wise", "Invoice-wise", "Ageing summary" }, SelectedIndex = 0 };
        outstandingSort = new ComboBox { MinWidth = 115, ItemsSource = new[] { "Customer", "Outstanding" }, SelectedIndex = 0 };
        outstandingDirection = new ComboBox { ItemsSource = new[] { "Ascending", "Descending" }, SelectedIndex = 0 };
        Field("Effective as of", outstandingDate);
        Field("Invoice origin year only", outstandingYear);
        Field("Customer name, code or invoice", outstandingSearch);
        Field("View", outstandingView);
        Field("Sort by", outstandingSort);
        Field("Direction", outstandingDirection);
        outstandingDate.SelectedDateChanged += (_, _) => ClearOutstanding();
        outstandingYear.SelectionChanged += (_, _) => ClearOutstanding();
        outstandingSearch.TextChanged += (_, _) => ClearOutstanding();
        outstandingSort.SelectionChanged += (_, _) => ClearOutstanding();
        outstandingDirection.SelectionChanged += (_, _) => ClearOutstanding();
        outstandingView.SelectionChanged += (_, _) =>
        {
            outstandingSort.ItemsSource = outstandingView.SelectedIndex == 1
                ? new[] { "Customer", "Outstanding", "Invoice date", "Due date" } : new[] { "Customer", "Outstanding" };
            outstandingSort.SelectedIndex = 0;
            ClearOutstanding();
        };

        var actions = new WrapPanel { Margin = new Thickness(0,3,0,2) };
        header.Children.Add(actions);
        var reportState = new StackPanel { Margin = new Thickness(0,3,0,2) };
        Grid.SetRow(reportState, 1);
        layout.Children.Add(reportState);
        var pager = new WrapPanel { Margin = new Thickness(0,3,0,0) };
        Grid.SetRow(pager, 3);
        layout.Children.Add(pager);
        layout.SizeChanged += (_, _) => LimitHeader();
        pager.SizeChanged += (_, _) => LimitHeader();
        reportState.SizeChanged += (_, _) => LimitHeader();

        // Reserve a share of the remaining height for the virtualized results, even with the sections expanded.
        void LimitHeader() => headerScroll.MaxHeight = Math.Max(0, (layout.ActualHeight -
            pager.ActualHeight - pager.Margin.Top - reportState.ActualHeight - reportState.Margin.Top -
            reportState.Margin.Bottom) * 0.60);

        Button Action(string label, Func<Task> action, WrapPanel? panel = null)
        {
            var button = new Button { Content = label, Margin = new Thickness(0,0,5,2), Padding = new Thickness(6,2,6,2) };
            button.Click += async (_, _) => await action();
            (panel ?? actions).Children.Add(button);
            return button;
        }
        Action("Refresh", () => LoadOutstandingAsync(0));
        Action("Clear filters", async () =>
        {
            outstandingDate.SelectedDate = DateTime.Today;
            outstandingYear.SelectedIndex = 0;
            outstandingSearch.Clear();
            outstandingSort.SelectedIndex = outstandingDirection.SelectedIndex = 0;
            ClearCustomerClicked(this, new RoutedEventArgs());
            await LoadOutstandingAsync(0);
        });
        outstandingPrevious = Action("Previous", () => LoadOutstandingAsync(Math.Max(0,(outstandingReport?.Filter.Page ?? 0)-1)), pager);
        outstandingNext = Action("Next", () => LoadOutstandingAsync((outstandingReport?.Filter.Page ?? 0)+1), pager);
        outstandingOpen = Action("Open selected", OpenOutstandingSelectionAsync, pager);
        foreach (var label in new[] { "Print preview", "Print", "Save PDF", "CSV", "XLSX" })
            outstandingOutputs.Add(Action(label, () => OutputOutstandingAsync(label)));

        outstandingScope = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        outstandingStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,2,0,3) };
        reportState.Children.Add(outstandingScope);
        reportState.Children.Add(outstandingStatus);
        var cards = new WrapPanel();
        header.Children.Add(cards);
        foreach (var label in new[] { "Known invoice receivables", "Overdue", "Not yet due", "Due today",
            "Unknown due date", "Historical receipt advance" })
        {
            var value = new TextBlock { Style = (Style)FindResource("LedgerSummaryValue"),
                FontSize = 15, Margin = new Thickness(0,2,0,0) };
            outstandingCards.Add(value);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(value);
            cards.Children.Add(new Border { Style = (Style)FindResource("LedgerSummaryCard"), MinWidth = 105,
                Padding = new Thickness(7,4,7,4), Margin = new Thickness(0,0,5,3), Child = content });
        }
        var reconciliation = new Expander { Header = "Financial reconciliation and advances", Margin = new Thickness(0,2,0,2) };
        outstandingDetails = new StackPanel();
        reconciliation.Content = outstandingDetails;
        header.Children.Add(reconciliation);
        outstandingBars = new StackPanel();
        outstandingChart = new Expander { Header = "Ageing bars", Content = outstandingBars, Visibility = Visibility.Collapsed };
        header.Children.Add(outstandingChart);

        outstandingGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
            CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single,
            EnableRowVirtualization = true, EnableColumnVirtualization = true };
        AutomationProperties.SetName(outstandingGrid, "Outstanding report results");
        VirtualizingPanel.SetVirtualizationMode(outstandingGrid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(outstandingGrid, true);
        ScrollViewer.SetVerticalScrollBarVisibility(outstandingGrid, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(outstandingGrid, ScrollBarVisibility.Auto);
        Grid.SetRow(outstandingGrid, 2);
        outstandingGrid.SelectionChanged += (_, _) => ShowOutstandingDetails();
        outstandingGrid.MouseDoubleClick += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(outstandingGrid, source) is DataGridRow)
                await OpenOutstandingSelectionAsync();
        };
        layout.Children.Add(outstandingGrid);
        SetOutstandingYears(null);
        ClearOutstanding();

        void Field(string label, Control field)
        {
            var stack = new StackPanel { Margin = new Thickness(0,0,8,0) };
            stack.Children.Add(new Label { Content = label, Target = field, Padding = new Thickness(0,0,0,2) });
            AutomationProperties.SetName(field, label);
            stack.Children.Add(field);
            filters.Children.Add(stack);
        }
    }

    private void SetOutstandingYears(IReadOnlyList<CustomerLedgerOption>? years)
    {
        if (outstandingYear is null) return;
        outstandingYear.ItemsSource = new[] { new CustomerLedgerOption(Guid.Empty,"All origin years") }.Concat(years ?? []).ToArray();
        outstandingYear.SelectedIndex = 0;
    }

    private void ResetOutstanding()
    {
        if (outstandingDate is null) return;
        SetOutstandingYears(null);
        outstandingDate.DisplayDateEnd = DateTime.Today;
        outstandingDate.SelectedDate = DateTime.Today;
        outstandingSearch.Clear();
        ClearOutstanding();
    }

    private void ApplyOutstandingPermissions()
    {
        foreach (var button in outstandingOutputs)
            button.Visibility = access.Allows("CustomerLedger.OutputOutstanding") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearOutstanding(string message = "Select filters and refresh to load the report.")
    {
        if (outstandingStatus is null) return;
        outstandingRevision++;
        outstandingRequest?.Cancel();
        outstandingReport = null;
        outstandingGrid.ItemsSource = null;
        outstandingScope.Text = "";
        outstandingStatus.Text = message;
        outstandingDetails.Children.Clear();
        outstandingBars.Children.Clear();
        outstandingChart.IsExpanded = false;
        outstandingChart.Visibility = Visibility.Collapsed;
        foreach (var card in outstandingCards) card.Text = "—";
        outstandingPrevious.IsEnabled = outstandingNext.IsEnabled = outstandingOpen.IsEnabled = false;
        foreach (var button in outstandingOutputs) button.IsEnabled = false;
    }

    private OutstandingFilter? OutstandingQuery(int page)
    {
        if (outstandingDate.SelectedDate is not { } date || date > DateTime.Today)
        {
            outstandingStatus.Text = "Select an effective date no later than today.";
            return null;
        }
        var year = (outstandingYear.SelectedItem as CustomerLedgerOption)?.Id;
        return new(DateOnly.FromDateTime(date), selected?.Id, year == Guid.Empty ? null : year,
            outstandingSearch.Text, (OutstandingView)outstandingView.SelectedIndex, outstandingSort.SelectedIndex switch
            {
                1 => OutstandingSort.Amount, 2 => OutstandingSort.InvoiceDate, 3 => OutstandingSort.DueDate, _ => OutstandingSort.Customer
            }, outstandingDirection.SelectedIndex == 1 ? OutstandingDirection.Descending : OutstandingDirection.Ascending, page);
    }

    private bool IsOutstandingCurrent(int revision, Guid company) =>
        open && revision == outstandingRevision && access.CurrentCompanyId == company &&
        ReferenceEquals(Sections.SelectedItem, OutstandingTab);

    private async Task LoadOutstandingAsync(int page)
    {
        if (OutstandingQuery(page) is not { } query || service is not { } ledger ||
            access.CurrentCompanyId is not Guid company) return;
        ClearOutstanding("Loading outstanding and ageing…");
        var revision = outstandingRevision;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        outstandingRequest = cancellation;
        try
        {
            var result = await Task.Run(() => ledger.ExecuteAsync(new(company,CustomerLedgerAction.Outstanding,Outstanding:query),
                cancellation.Token), cancellation.Token);
            if (!IsOutstandingCurrent(revision, company)) return;
            if (result.Outstanding is not { } report)
            {
                outstandingStatus.Text = result.Message ?? "The report is unavailable. Verify your access and refresh.";
                return;
            }
            ShowOutstanding(report);
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(outstandingRequest,cancellation)) outstandingRequest = null; }
    }

    private void ShowOutstanding(OutstandingReport report)
    {
        outstandingReport = report;
        var filter = report.Filter;
        outstandingScope.Text = $"Effective as of {report.Context.AsOf:dd MMM yyyy}  •  {report.Context.CustomerScope}  •  {report.Context.OriginYearScope}";
        var first = (long)filter.Page * filter.PageSize;
        var rowStatus = report.TotalRows == 0 ? "No matching records." : filter.View == OutstandingView.Ageing
            ? "Six ageing categories." : first >= report.TotalRows ? "This page has no rows. Go back or refresh."
            : $"Showing {first+1:N0}–{Math.Min(first+filter.PageSize,report.TotalRows):N0} of {report.TotalRows:N0}.";
        outstandingStatus.Text = rowStatus + " " + Report.ReportStatus(report) +
            (report.AuthoritativeInvoiceMinor is null ? " Complete filtered invoice receivables unavailable." : "");
        long?[] values = [report.Ageing.KnownInvoiceMinor,report.Ageing.Overdue,report.Ageing.NotYetDue,
            report.Ageing.DueToday,report.Ageing.UnknownDueDate,report.Measures.HistoricalAdvance];
        for (var i = 0; i < values.Length; i++) outstandingCards[i].Text = Report.Money(values[i]);
        outstandingGrid.Columns.Clear();
        var columns = Report.Columns(filter.View);
        for (var i = 0; i < columns.Length; i++)
            outstandingGrid.Columns.Add(new DataGridTextColumn { Header = columns[i], Binding = new Binding($"[{i}]"),
                Width = filter.View == OutstandingView.Ageing ? new DataGridLength(i == 0 ? 2 : 1, DataGridLengthUnitType.Star)
                    : new DataGridLength(i == columns.Length-1 ? 210 : 125), MinWidth = 85 });
        outstandingGrid.ItemsSource = Report.Detail(report).Select(row => row.Select(Report.Cell).ToArray()).ToArray();
        outstandingPrevious.IsEnabled = filter.View != OutstandingView.Ageing && filter.Page > 0;
        outstandingNext.IsEnabled = filter.View != OutstandingView.Ageing && first+filter.PageSize < report.TotalRows;
        foreach (var button in outstandingOutputs) button.IsEnabled = true;
        if (filter.View == OutstandingView.Ageing)
        {
            outstandingChart.Visibility = Visibility.Visible;
            // The chart displays report amounts. Scaling does not feed any financial value.
            var maximum = report.Ageing.Buckets.Values.Max();
            foreach (var bucket in Enum.GetValues<AgeingBucket>())
            {
                var strip = new DockPanel { Margin = new Thickness(0,1,0,1) };
                var label = new TextBlock { Width = 270, Text = Report.Bucket(bucket) + "  " + Report.Money(report.Ageing.Buckets[bucket]) };
                DockPanel.SetDock(label, Dock.Left);
                strip.Children.Add(label);
                strip.Children.Add(new ProgressBar { Height = 11, Maximum = Math.Max(1, maximum),
                    Value = report.Ageing.Buckets[bucket], IsHitTestVisible = false });
                outstandingBars.Children.Add(strip);
            }
        }
        ShowOutstandingDetails();
    }

    private void ShowOutstandingDetails()
    {
        if (outstandingReport is not { } report) return;
        var index = outstandingGrid.SelectedIndex;
        var customer = report.Filter.View == OutstandingView.Customers && index >= 0 ? report.Customers[index] : null;
        outstandingOpen.Content = report.Filter.View == OutstandingView.Customers ? "Show customer invoices" : "View issued invoice";
        outstandingOpen.IsEnabled = index >= 0 && (customer is not null ||
            report.Filter.View == OutstandingView.Invoices && report.Context.CanOpenFullInvoice && OpenOutstandingInvoice is not null);
        outstandingDetails.Children.Clear();
        Add((customer is null ? "All customers in the report scope. " : customer.Name + " • " +
            Report.CustomerStatus(customer) + $" • {customer.AffectedInvoices:N0} affected invoices. ") + Report.ScopeNote);
        Add($"Current operational amounts use {report.Context.CurrentBusinessDate:dd MMM yyyy}. Observed {report.Context.ObservedUtc:u}.");
        foreach (var line in Report.Reconciliation(customer?.Measures ?? report.Measures))
            Add(Report.Cell(line[0]) + "  •  " + Report.Cell(line[1]));

        void Add(string value) => outstandingDetails.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
    }

    private async Task OpenOutstandingSelectionAsync()
    {
        var index = outstandingGrid.SelectedIndex;
        if (outstandingReport is not { } report || index < 0) return;
        if (report.Filter.View == OutstandingView.Customers)
        {
            var customer = report.Customers[index];
            var option = new CustomerLedgerOption(customer.Id, customer.Code + " — " + customer.Name);
            search.Cancel();
            Customer.SearchItemsSource = new[] { option };
            Customer.SelectedItem = option;
            outstandingView.SelectedIndex = (int)OutstandingView.Invoices;
            await LoadOutstandingAsync(0);
        }
        else if (report.Filter.View == OutstandingView.Invoices && report.Context.CanOpenFullInvoice &&
            OpenOutstandingInvoice is { } openInvoice)
        {
            var revision = outstandingRevision;
            await openInvoice(report.Context.CompanyId,report.Invoices[index].Id,() => IsOutstandingCurrent(revision,report.Context.CompanyId));
        }
    }

    private async Task OutputOutstandingAsync(string action)
    {
        if (outstandingReport is not { } current || service is not { } ledger || !access.Allows("CustomerLedger.OutputOutstanding")) return;
        var company = current.Context.CompanyId;
        var revision = outstandingRevision;
        foreach (var button in outstandingOutputs) button.IsEnabled = false;
        try
        {
            outstandingStatus.Text = "Preparing the complete filtered report…";
            var result = await Task.Run(() => ledger.ExecuteAsync(new(company,CustomerLedgerAction.OutstandingOutput,
                Outstanding:current.Filter with {Page=0}),lifetime),lifetime);
            if (!IsOutstandingCurrent(revision,company)) return;
            if (result.Outstanding is not { } report)
            {
                outstandingStatus.Text = result.Message ?? "Report output is unavailable.";
                return;
            }
            var owner = Window.GetWindow(this);
            if (action is "CSV" or "XLSX")
            {
                var xlsx = action == "XLSX";
                var file = new SaveFileDialog { FileName = "outstanding-and-ageing", AddExtension = true,
                    Filter = xlsx ? "Excel workbook (*.xlsx)|*.xlsx" : "CSV (*.csv)|*.csv" };
                if (file.ShowDialog(owner) != true || !IsOutstandingCurrent(revision,company)) return;
                await Task.Run(() => ReceiptHistoryExport.WriteTable(file.FileName,Report.Title,
                    Report.Metadata(report).Append(Report.Columns(report.Filter.View)).Concat(Report.Detail(report)),xlsx),lifetime);
                if (IsOutstandingCurrent(revision,company)) outstandingStatus.Text = $"Report exported. Generated {report.Context.ObservedUtc:u}.";
                return;
            }
            var document = Report.Render(report);
            if (action == "Print preview")
            {
                new Window { Title = Report.Title, Owner = owner, Width = 1050, Height = 750,
                    Content = new FlowDocumentPageViewer { Document = document } }.ShowDialog();
                return;
            }
            var printer = new PrintDialog { PrintTicket = new PrintTicket { PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4),
                PageOrientation = PageOrientation.Landscape } };
            if (printer.ShowDialog() != true || !IsOutstandingCurrent(revision,company)) return;
            if (action == "Save PDF" && printer.PrintQueue?.Name.Contains("PDF",StringComparison.OrdinalIgnoreCase) != true)
            {
                outstandingStatus.Text = "Choose a Windows PDF printer to save this report as PDF.";
                return;
            }
            printer.PrintDocument(new FinancialDocumentPaginator(((IDocumentPaginatorSource)document).DocumentPaginator,Report.Title),Report.Title);
            outstandingStatus.Text = $"Report submitted to Windows printing. Generated {report.Context.ObservedUtc:u}.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or PrintSystemException or NotSupportedException)
        {
            if (IsOutstandingCurrent(revision,company)) outstandingStatus.Text = "The requested report output could not be completed.";
        }
        finally
        {
            if (IsOutstandingCurrent(revision,company))
                foreach (var button in outstandingOutputs) button.IsEnabled = true;
        }
    }
}
