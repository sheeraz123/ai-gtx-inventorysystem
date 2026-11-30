using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerOutstandingStore(BillingDbContext db, Guid company, Guid actor)
{
    private sealed record Ledger(Guid Id, Guid Customer, Guid Year, string Source, Guid Document, Guid? Original,
        DateOnly Date, DateTime PostedUtc, long Debit, long Credit, string Reference);
    private sealed record Allocation(Guid Id, Guid Customer, Guid Invoice, Guid Recognition, Guid? Original,
        DateOnly Date, long Amount, bool IssuedInvoice);
    private sealed record Issued(Guid Id, Guid Customer, Guid? Year, DateOnly Date, string? Number,
        string? Official, Guid? OfficialYear, string? Snapshot);
    internal sealed record Projection(string CompanyName, string CustomerScope, string OriginYearScope,
        List<OutstandingCustomer> Customers, OutstandingInvoice[] Invoices, OutstandingAgeing Ageing,
        OutstandingMeasures Measures, long? CompleteInvoiceMinor);

    internal async Task<CustomerLedgerResult> ReadAsync(OutstandingFilter? filter, bool canOpenInvoice, bool completeOutput, CancellationToken ct)
    {
        var observed = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(observed.LocalDateTime);
        if (filter is null || filter.AsOf == DateOnly.MinValue || filter.AsOf > today ||
            filter.Page < 0 || filter.PageSize is < 1 or > 200 || (long)filter.Page * filter.PageSize > int.MaxValue ||
            filter.Search is null || filter.Search.Length > 120 || filter.Search.Any(char.IsControl) ||
            !Enum.IsDefined(filter.View) || !Enum.IsDefined(filter.Sort) || !Enum.IsDefined(filter.Direction) ||
            filter.View != OutstandingView.Invoices && filter.Sort is not (OutstandingSort.Customer or OutstandingSort.Amount))
            return new(CompanyOutcome.InvalidInput, "Choose a valid historical date, sort and page.");
        var (data, error) = await ProjectAsync(filter, today, ct);
        if (data is null) return error!;
        var offset = completeOutput ? 0 : filter.Page * filter.PageSize;
        var limit = completeOutput ? int.MaxValue : filter.PageSize;
        var page = filter.View == OutstandingView.Customers ? SortCustomers(data.Customers, filter).Skip(offset).Take(limit).ToArray() : [];
        var invoicePage = filter.View == OutstandingView.Invoices ? SortInvoices(data.Invoices, filter).Skip(offset).Take(limit).ToArray() : [];
        var context = new OutstandingContext(company, filter.AsOf, today, observed.UtcDateTime, canOpenInvoice,
            data.CompanyName, data.CustomerScope, data.OriginYearScope);
        var totalRows = filter.View switch { OutstandingView.Customers => data.Customers.Count, OutstandingView.Invoices => data.Invoices.Length,
            _ => data.Ageing.Buckets.Count };
        return new(CompanyOutcome.Success, Outstanding: new(context, filter, page, invoicePage,
            totalRows, data.Ageing, data.Measures, data.CompleteInvoiceMinor,
            data.Customers.Count(x => !x.HistoryComplete), data.Customers.Sum(x => x.AffectedInvoices)));
    }

    internal async Task<(Projection? Data, CustomerLedgerResult? Error)> ProjectAsync(OutstandingFilter filter, DateOnly today, CancellationToken ct)
    {
        var years = await db.Set<FinancialYear>().Where(x => x.CompanyId == company).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        if (filter.InvoiceOriginYearId is Guid year && !years.ContainsKey(year))
            return (null, new(CompanyOutcome.InvalidInput, "Choose an invoice origin year in the active company."));
        var caption = await db.Set<Company>().Where(x => x.Id == company)
            .Select(x => x.DisplayName ?? x.LegalName).SingleAsync(ct);

        var scope = db.Set<Customer>().Where(x => x.CompanyId == company &&
            (filter.CustomerId == null || x.Id == filter.CustomerId));
        var customers = await scope.Select(x => new { x.Id, x.Code, x.LegalName }).ToArrayAsync(ct);
        if (filter.CustomerId.HasValue && customers.Length == 0)
            return (null, new(CompanyOutcome.NotFound, "The customer is unavailable in the active company."));
        var names = customers.ToDictionary(x => x.Id, x => x.LegalName);
        var entries = new CustomerLedgerPosting(db, company, actor).Entries.AsNoTracking();
        var ledger = await entries.Where(x => x.EffectiveDate <= today &&
                (filter.CustomerId == null || x.CustomerId == filter.CustomerId))
            .Select(x => new Ledger(x.Id, x.CustomerId, x.FinancialYearId, x.Source, x.DocumentId, x.OriginalId,
                x.EffectiveDate, x.PostedUtc, x.DebitMinor, x.CreditMinor, x.Reference)).ToArrayAsync(ct);
        var effective = ledger.Where(x => x.Date <= filter.AsOf).ToArray();
        var byCustomer = effective.ToLookup(x => x.Customer);
        var byId = effective.ToDictionary(x => x.Id);
        var recognitions = effective.Where(x => x.Source == "Invoice").ToLookup(x => x.Document);
        var cancellations = effective.Where(x => x.Source == "InvoiceReversal").ToLookup(x => x.Document);
        var allocations = new CustomerAllocationStore(db, company, actor);
        var currentAllocations = await allocations.Events.AsNoTracking().Where(x => x.EffectiveDate <= today &&
                (filter.CustomerId == null || x.CustomerId == filter.CustomerId))
            .Select(x => new Allocation(x.Id, x.CustomerId, x.InvoiceId, x.RecognitionId, x.OriginalId,
                x.EffectiveDate, x.AmountMinor, db.Set<SalesInvoice>().Any(i => i.Id == x.InvoiceId &&
                    i.CompanyId == company && i.CustomerId == x.CustomerId && i.LedgerId != null &&
                    i.Date <= x.EffectiveDate))).ToArrayAsync(ct);
        var allocationRows = currentAllocations.Where(x => x.Date <= filter.AsOf).ToArray();
        var allocationByInvoice = allocationRows.ToLookup(x => x.Invoice);
        var issued = await db.Set<SalesInvoice>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.LedgerId != null && x.CustomerId != null &&
                (filter.CustomerId == null || x.CustomerId == filter.CustomerId) && x.Date <= filter.AsOf)
            .Select(x => new Issued(x.Id, x.CustomerId!.Value, x.FinancialYearId, x.Date, x.Number,
                db.Set<DocumentNumberLedger>().Where(n => n.CompanyId == company && n.Id == x.LedgerId)
                    .Select(n => n.CompleteNumber).FirstOrDefault(),
                db.Set<DocumentNumberLedger>().Where(n => n.CompanyId == company && n.Id == x.LedgerId)
                    .Select(n => (Guid?)n.FinancialYearId).FirstOrDefault(),
                db.Set<InvoiceSnapshot>().Where(s => s.CompanyId == company && s.LedgerId == x.LedgerId)
                    .Select(s => s.SnapshotJson).FirstOrDefault())).ToArrayAsync(ct);

        var badAllocations = InvalidAllocationInvoices(allocationRows, byId);
        var invalidReceiptSources = allocationRows.Where(x => badAllocations.Contains(x.Invoice))
            .ToLookup(x => x.Customer, x => x.Recognition);
        var currentBadAllocations = filter.AsOf == today ? badAllocations :
            InvalidAllocationInvoices(currentAllocations, ledger.ToDictionary(x => x.Id));
        var invalidCurrentSources = currentAllocations.Where(x => currentBadAllocations.Contains(x.Invoice))
            .ToLookup(x => x.Customer, x => x.Recognition);

        var invoices = issued.Select(x => BuildInvoice(x, names.GetValueOrDefault(x.Customer, ""), filter.AsOf,
            recognitions[x.Id], cancellations[x.Id], allocationByInvoice[x.Id], badAllocations.Contains(x.Id),
            x.Year is Guid origin ? years.GetValueOrDefault(origin) : null)).ToArray();
        var issuedById = issued.ToDictionary(x => x.Id);
        bool LinkedInvoice(Guid id, Guid customer) => issuedById.TryGetValue(id, out var invoice) && invoice.Customer == customer;
        var orphanInvoices = effective.Where(x => x.Source is "Invoice" or "InvoiceReversal")
            .Where(x => !LinkedInvoice(x.Document, x.Customer)).ToLookup(x => x.Customer);
        var orphanAllocations = allocationRows.Where(x => !LinkedInvoice(x.Invoice, x.Customer)).ToLookup(x => x.Customer);
        if (filter.InvoiceId is Guid selected && !invoices.Any(x => x.Id == selected &&
            (filter.InvoiceOriginYearId == null || x.OriginYearId == filter.InvoiceOriginYearId)))
            return (null, new(CompanyOutcome.NotFound, "The issued invoice is unavailable in this report scope."));

        var term = filter.Search.Trim();
        bool Match(string? value) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        var customerMatches = customers.Where(x => term.Length == 0 || Match(x.Code) || Match(x.LegalName)).Select(x => x.Id).ToHashSet();
        var filteredInvoices = invoices.Where(x =>
            (filter.InvoiceOriginYearId == null || x.OriginYearId == filter.InvoiceOriginYearId) &&
            (filter.InvoiceId == null || x.Id == filter.InvoiceId) &&
            (x.OutstandingMinor != 0 || filter.InvoiceId.HasValue) &&
            (customerMatches.Contains(x.CustomerId) || Match(x.Number))).ToArray();
        var matchedInvoiceCustomers = filteredInvoices.Select(x => x.CustomerId).ToHashSet();
        var reportCustomers = customers.Where(x => filter.InvoiceId.HasValue
            ? matchedInvoiceCustomers.Contains(x.Id)
            : customerMatches.Contains(x.Id) || matchedInvoiceCustomers.Contains(x.Id)).ToArray();

        var historicalFunds = (await allocations.FundsByCustomerAsync(filter.CustomerId, filter.AsOf, ct)).ToLookup(x => x.CustomerId, x => x.Fund);
        var currentFunds = filter.AsOf == today ? historicalFunds :
            (await allocations.FundsByCustomerAsync(filter.CustomerId, today, ct)).ToLookup(x => x.CustomerId, x => x.Fund);
        var currentLedger = ledger.ToLookup(x => x.Customer);
        var allInvoices = invoices.ToLookup(x => x.CustomerId);
        var visibleInvoices = filteredInvoices.ToLookup(x => x.CustomerId);
        var rows = new List<OutstandingCustomer>();
        foreach (var customer in reportCustomers)
        {
            ct.ThrowIfCancellationRequested();
            var all = allInvoices[customer.Id];
            var visible = visibleInvoices[customer.Id];
            var customerLedger = byCustomer[customer.Id].ToArray();
            var issues = all.SelectMany(x => x.Issues).ToHashSet();
            if (orphanInvoices.Contains(customer.Id)) issues.Add(OutstandingIssue.InvoiceLink);
            if (orphanAllocations.Contains(customer.Id)) issues.Add(OutstandingIssue.Allocation);
            var known = visible.Sum(x => x.OutstandingMinor.GetValueOrDefault());
            var orphanCount = orphanInvoices[customer.Id].Select(x => x.Document)
                .Concat(orphanAllocations[customer.Id].Select(x => x.Invoice)).Distinct().Count();
            var affected = all.Count(x => x.OutstandingMinor == null) + orphanCount;
            var measures = Reconcile(customerLedger, byId, currentLedger[customer.Id],
                all.Sum(x => x.OutstandingMinor.GetValueOrDefault()), historicalFunds[customer.Id],
                currentFunds[customer.Id], invalidReceiptSources[customer.Id],
                invalidCurrentSources[customer.Id], issues);
            var filteredComplete = orphanCount == 0 && visible.All(x => x.OutstandingMinor.HasValue);
            rows.Add(new(customer.Id, customer.Code, customer.LegalName, known, filteredComplete ? known : null,
                affected, measures, issues.Order().ToArray(), customerLedger.Where(x => !Classified(x.Source))
                    .Select(x => x.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), Summarize(visible)));
        }

        var ageing = Summarize(filteredInvoices);
        var customerCaption = filter.CustomerId.HasValue ? customers[0].Code + " — " + customers[0].LegalName : "All customers";
        return (new(caption, customerCaption, filter.InvoiceOriginYearId is Guid originYear ? years[originYear] : "All origin years",
            rows, filteredInvoices, ageing, SumMeasures(rows), rows.All(x => x.InvoiceMinor.HasValue) ? ageing.KnownInvoiceMinor : null), null);
    }

    private static HashSet<Guid> InvalidAllocationInvoices(Allocation[] rows, IReadOnlyDictionary<Guid, Ledger> ledger)
    {
        var byId = rows.ToDictionary(x => x.Id);
        var invalid = rows.Where(a => !ValidAllocation(a, ledger, byId)).Select(a => a.Invoice).ToHashSet();
        foreach (var releases in rows.Where(x => x.Original.HasValue).GroupBy(x => x.Original!.Value))
            if (byId.TryGetValue(releases.Key, out var original) && releases.Sum(x => x.Amount) > original.Amount)
                invalid.Add(original.Invoice);
        return invalid;
    }

    private static bool ValidAllocation(Allocation allocation, IReadOnlyDictionary<Guid, Ledger> ledger,
        IReadOnlyDictionary<Guid, Allocation> allocations)
    {
        if (!allocation.IssuedInvoice || allocation.Amount <= 0 || !ledger.TryGetValue(allocation.Recognition, out var source) ||
            source.Customer != allocation.Customer || source.Date > allocation.Date ||
            source.Source is not ("ReceiptPayment" or "ChequeClearance")) return false;
        return allocation.Original is not Guid originalId ||
            allocations.TryGetValue(originalId, out var original) && original.Original is null &&
            original.Customer == allocation.Customer && original.Invoice == allocation.Invoice &&
            original.Recognition == allocation.Recognition && original.Date <= allocation.Date;
    }

    private static OutstandingInvoice BuildInvoice(Issued invoice, string customer, DateOnly asOf,
        IEnumerable<Ledger> recognized, IEnumerable<Ledger> cancelled, IEnumerable<Allocation> allocations, bool badAllocation,
        string? originYear)
    {
        var debits = recognized.ToArray();
        var reversals = cancelled.ToArray();
        var debit = debits.FirstOrDefault();
        var reversal = reversals.FirstOrDefault();
        var (due, documentValue) = ReadSnapshot(invoice.Snapshot);
        var days = due is DateOnly date ? asOf.DayNumber - date.DayNumber : (int?)null;
        var issues = new List<OutstandingIssue>();
        if (debit is null) issues.Add(OutstandingIssue.MissingRecognition);
        if (invoice.Official is null || invoice.OfficialYear != invoice.Year || invoice.Number != invoice.Official ||
            debit is not null && (debits.Length != 1 || debit.Customer != invoice.Customer || debit.Year != invoice.Year ||
                debit.Date != invoice.Date || debit.Reference != invoice.Official || debit.Original != null ||
                debit.Debit <= 0 || debit.Credit != 0 || documentValue.HasValue && documentValue != debit.Debit))
            issues.Add(OutstandingIssue.InvoiceLink);
        if (reversal is not null && (reversals.Length != 1 || debit is null || reversal.Customer != debit.Customer ||
            reversal.Year != debit.Year || reversal.Date < debit.Date || reversal.Reference != debit.Reference ||
            reversal.Original != debit.Id || reversal.Debit != 0 || reversal.Credit != debit.Debit))
            issues.Add(OutstandingIssue.Cancellation);
        long net = 0;
        foreach (var day in allocations.GroupBy(x => x.Date).OrderBy(x => x.Key))
        {
            net = checked(net + day.Sum(x => x.Original.HasValue ? checked(-x.Amount) : x.Amount));
            if (net < 0 || debit is not null && net > debit.Debit || reversal is not null && day.Key > reversal.Date)
                badAllocation = true;
        }
        if (badAllocation || reversal is not null && net != 0 ||
            allocations.Any(x => x.Customer != invoice.Customer || x.Date < invoice.Date))
            issues.Add(OutstandingIssue.Allocation);
        long? outstanding = issues.Count == 0 && debit is not null ? checked(debit.Debit - (reversal?.Credit ?? 0) - net) : null;
        return new(invoice.Id, invoice.Customer, customer, invoice.Year, invoice.Official ?? invoice.Number, invoice.Date,
            due, days, days switch
            {
                null => AgeingBucket.UnknownDueDate,
                < 0 => AgeingBucket.NotYetDue,
                <= 30 => AgeingBucket.Days0To30,
                <= 60 => AgeingBucket.Days31To60,
                <= 90 => AgeingBucket.Days61To90,
                _ => AgeingBucket.Days90Plus
            }, documentValue, outstanding, debit?.PostedUtc, reversal?.PostedUtc, issues.ToArray(), documentValue is null,
            originYear, outstanding.HasValue ? checked(debit!.Debit - (reversal?.Credit ?? 0)) : null,
            outstanding.HasValue ? net : null);
    }

    private static (DateOnly? Due, long? Total) ReadSnapshot(string? json)
    {
        if (json is null) return (null, null);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);
            DateOnly? due = root.TryGetProperty("Draft", out var draft) && draft.ValueKind == JsonValueKind.Object &&
                draft.TryGetProperty("DueDate", out var date) && date.ValueKind == JsonValueKind.String &&
                DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed) ? parsed : null;
            long? total = root.TryGetProperty("Amounts", out var amounts) && amounts.ValueKind == JsonValueKind.Object &&
                amounts.TryGetProperty("Total", out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetDecimal(out var gross) && gross >= 0 && gross <= long.MaxValue / 100m &&
                decimal.Truncate(gross * 100m) == gross * 100m ? CustomerLedgerPosting.ToMinor(gross) : null;
            return (due, total);
        }
        catch (JsonException) { return (null, null); }
    }

    private static OutstandingMeasures Reconcile(Ledger[] ledger, IReadOnlyDictionary<Guid, Ledger> byId,
        IEnumerable<Ledger> currentLedger, long invoices, IEnumerable<CustomerAllocationStore.Fund> historical,
        IEnumerable<CustomerAllocationStore.Fund> current, IEnumerable<Guid> invalidHistoricalSources, IEnumerable<Guid> invalidCurrentSources,
        HashSet<OutstandingIssue> issues)
    {
        var openings = ledger.Where(x => x.Source is "Opening" or "OpeningReversal").ToArray();
        var adjustments = ledger.Where(x => x.Source is "DebitAdjustment" or "CreditAdjustment" or
            "DebitAdjustmentReversal" or "CreditAdjustmentReversal").ToArray();
        if (openings.Any(x => x.Source == "OpeningReversal" &&
            (!LinkedReversal(x, "Opening", byId, out var original) || x.Date != original!.Date ||
                x.Debit != original.Credit || x.Credit != original.Debit)))
            issues.Add(OutstandingIssue.OpeningLink);
        if (adjustments.Where(x => x.Source.EndsWith("Reversal", StringComparison.Ordinal))
            .GroupBy(x => x.Original).Any(group =>
            {
                var first = group.First();
                return !LinkedReversal(first, first.Source[..^8], byId, out var original) ||
                    group.Any(x => !LinkedReversal(x, x.Source[..^8], byId, out _) || x.Source != first.Source ||
                        (first.Source == "DebitAdjustmentReversal" ? x.Debit != 0 || x.Credit <= 0 : x.Credit != 0 || x.Debit <= 0)) ||
                    group.Sum(x => x.Debit) > original!.Credit || group.Sum(x => x.Credit) > original.Debit;
            })) issues.Add(OutstandingIssue.AdjustmentLink);
        if (ledger.Any(x => !Classified(x.Source)))
            issues.Add(OutstandingIssue.UnclassifiedLedgerSource);

        var historicalSources = historical.ToArray();
        var currentSources = current.ToArray();
        var invalidHistorical = invalidHistoricalSources.ToHashSet();
        var recognizedHistorical = ledger.Where(x => x.Source is "ReceiptPayment" or "ChequeClearance").ToDictionary(x => x.Id);
        invalidHistorical.UnionWith(ledger.Where(x => InvalidReceiptReversal(x, recognizedHistorical) && x.Original.HasValue)
            .Select(x => x.Original!.Value));
        var knownAdvance = historicalSources.Where(x => ValidFund(x) && !invalidHistorical.Contains(x.Id))
            .Sum(x => x.HistoricalFree);
        var historicalReliable = invalidHistorical.Count == 0 && SourcesMatch(ledger, historicalSources);
        var currentReliable = !invalidCurrentSources.Any() && SourcesMatch(currentLedger, currentSources) &&
            currentSources.All(x => x.Reserved >= 0 && x.Reserved <= x.HistoricalFree);
        if (!historicalReliable) issues.Add(OutstandingIssue.ReceiptSource);
        var openingDebit = openings.Sum(x => x.Debit);
        var openingCredit = openings.Sum(x => x.Credit);
        var adjustmentDebit = adjustments.Sum(x => x.Debit);
        var adjustmentCredit = adjustments.Sum(x => x.Credit);
        long? balance = issues.Count == 0 ? checked(ledger.Sum(x => x.Debit) - ledger.Sum(x => x.Credit)) : null;
        long? bridge = balance.HasValue
            ? checked(invoices + (openingDebit - openingCredit) + (adjustmentDebit - adjustmentCredit) - knownAdvance) : null;
        long? difference = balance.HasValue ? checked(balance.Value - bridge!.Value) : null;
        if (difference is not (null or 0))
        {
            issues.Add(OutstandingIssue.BridgeDifference);
            balance = null;
        }
        return new(openingDebit, openingCredit, adjustmentDebit, adjustmentCredit, knownAdvance,
            historicalReliable ? knownAdvance : null, currentReliable ? currentSources.Sum(x => x.Free) : null,
            currentReliable ? currentSources.Sum(x => x.Reserved) : null, balance, bridge, difference);
    }

    private static bool Classified(string source) => source is "Opening" or "OpeningReversal" or "Invoice" or "InvoiceReversal" or
        "ReceiptPayment" or "ReceiptPaymentReversal" or "ChequeClearance" or "ChequeReturn" or "RefundPayment" or
        "RefundPaymentReversal" or "RefundPaymentCancellation" or "DebitAdjustment" or "CreditAdjustment" or
        "DebitAdjustmentReversal" or "CreditAdjustmentReversal";

    private static bool LinkedReversal(Ledger reversal, string source, IReadOnlyDictionary<Guid, Ledger> byId, out Ledger? original)
    {
        original = null;
        return reversal.Original is Guid id && byId.TryGetValue(id, out original) && original.Source == source &&
            original.Customer == reversal.Customer && reversal.Date >= original.Date;
    }

    private static bool SourcesMatch(IEnumerable<Ledger> ledger, CustomerAllocationStore.Fund[] funds)
    {
        var recognized = ledger.Where(x => x.Source is "ReceiptPayment" or "ChequeClearance").ToDictionary(x => x.Id);
        return recognized.Keys.ToHashSet().SetEquals(funds.Select(x => x.Id)) &&
            funds.All(ValidFund) &&
            !ledger.Any(x => InvalidReceiptReversal(x, recognized));
    }

    private static bool InvalidReceiptReversal(Ledger entry, IReadOnlyDictionary<Guid, Ledger> recognized) =>
        entry.Source is ("ReceiptPaymentReversal" or "ChequeReturn") &&
        (entry.Original is not Guid id || !recognized.TryGetValue(id, out var source) || source.Date > entry.Date ||
            source.Source != (entry.Source == "ChequeReturn" ? "ChequeClearance" : "ReceiptPayment") ||
            entry.Debit <= 0 || entry.Credit != 0);

    private static bool ValidFund(CustomerAllocationStore.Fund fund) => fund.HistoricalFree >= 0 &&
        fund.Allocated >= 0 && fund.Reversed >= 0 && fund.Reversed <= fund.Recognized;

    private static OutstandingAgeing Summarize(IEnumerable<OutstandingInvoice> candidates)
    {
        var invoices = candidates.Where(x => x.OutstandingMinor > 0).ToArray();
        var groups = invoices.ToLookup(x => x.Bucket);
        return new(invoices.Sum(x => x.OutstandingMinor.GetValueOrDefault()),
            invoices.Where(x => x.DaysOverdue > 0).Sum(x => x.OutstandingMinor.GetValueOrDefault()),
            groups[AgeingBucket.NotYetDue].Sum(x => x.OutstandingMinor.GetValueOrDefault()),
            invoices.Where(x => x.DaysOverdue == 0).Sum(x => x.OutstandingMinor.GetValueOrDefault()),
            groups[AgeingBucket.UnknownDueDate].Sum(x => x.OutstandingMinor.GetValueOrDefault()),
            Enum.GetValues<AgeingBucket>().ToDictionary(x => x, x => groups[x].Sum(i => i.OutstandingMinor.GetValueOrDefault())),
            Enum.GetValues<AgeingBucket>().ToDictionary(x => x, x => groups[x].Count()));
    }

    private static OutstandingMeasures SumMeasures(List<OutstandingCustomer> rows)
    {
        var values = rows.Select(x => x.Measures).ToArray();
        long? Complete(Func<OutstandingMeasures, long?> field) =>
            values.All(x => field(x).HasValue) ? values.Sum(x => field(x).GetValueOrDefault()) : null;
        return new(values.Sum(x => x.OpeningDebit), values.Sum(x => x.OpeningCredit), values.Sum(x => x.AdjustmentDebit),
            values.Sum(x => x.AdjustmentCredit), values.Sum(x => x.KnownHistoricalAdvance), Complete(x => x.HistoricalAdvance),
            Complete(x => x.CurrentRefundableAdvance), Complete(x => x.CurrentRefundEncumbrance),
            Complete(x => x.AuthoritativeBalance), Complete(x => x.AllOriginBridge), Complete(x => x.BridgeDifference));
    }

    private static IOrderedEnumerable<OutstandingCustomer> SortCustomers(IEnumerable<OutstandingCustomer> rows, OutstandingFilter filter)
    {
        var descending = filter.Direction == OutstandingDirection.Descending;
        return (filter.Sort == OutstandingSort.Amount
            ? Order(rows.OrderBy(x => x.InvoiceMinor is null), x => x.InvoiceMinor, descending)
            : Order(rows.OrderBy(_ => 0), x => x.Name, descending, StringComparer.OrdinalIgnoreCase)).ThenBy(x => x.Id);
    }

    private static IOrderedEnumerable<OutstandingInvoice> SortInvoices(IEnumerable<OutstandingInvoice> rows, OutstandingFilter filter)
    {
        var descending = filter.Direction == OutstandingDirection.Descending;
        var sorted = filter.Sort switch
        {
            OutstandingSort.InvoiceDate => Order(rows.OrderBy(_ => 0), x => x.InvoiceDate, descending),
            OutstandingSort.DueDate => Order(rows.OrderBy(x => x.DueDate is null), x => x.DueDate, descending),
            OutstandingSort.Amount => Order(rows.OrderBy(x => x.OutstandingMinor is null), x => x.OutstandingMinor, descending),
            _ => Order(rows.OrderBy(_ => 0), x => x.Customer, descending, StringComparer.OrdinalIgnoreCase)
        };
        return sorted.ThenBy(x => x.Id);
    }

    private static IOrderedEnumerable<T> Order<T, TKey>(IOrderedEnumerable<T> rows, Func<T, TKey> key,
        bool descending, IComparer<TKey>? comparer = null) =>
        descending ? rows.ThenByDescending(key, comparer) : rows.ThenBy(key, comparer);
}
