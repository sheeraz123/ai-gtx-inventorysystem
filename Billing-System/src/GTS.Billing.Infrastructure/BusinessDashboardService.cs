using System.Globalization;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed class BusinessDashboardService(DevelopmentDatabase database,AuthenticationService authentication,
    IApplicationOperationCoordinator operations)
{
    private Task<T> ReadAsync<T>(Func<BillingDbContext,AuthenticatedIdentity,CancellationToken,Task<T>> read,CancellationToken ct)=>
        Task.Run(async ()=>
        {
            T result=default!;
            await operations.RunAsync(async token=>result=await authentication.RunAuthenticatedAsync(async actor=>
            {
                await using var db=database.OpenExistingReadOnly();
                db.ChangeTracker.QueryTrackingBehavior=QueryTrackingBehavior.NoTracking;
                await db.Database.OpenConnectionAsync(token);
                await using var snapshot=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
                await using var enlistment=await db.Database.UseTransactionAsync(snapshot,token);
                if(await ScopedAccess.VerifyAsync(db,database.ExpectedInstallationId(),actor,token)!=CompanyOutcome.Success)
                    throw new UnauthorizedAccessException("Sign in again to view the dashboard.");
                return await read(db,actor,token);
            },token),ct);
            return result;
        },ct);

    public Task<BusinessDashboardScope> ScopeAsync(CancellationToken ct)=>ReadAsync(async (db,actor,token)=>
    {
        var access=await ScopedAccess.SnapshotAsync(db,actor.UserId,token);
        var companies=await db.Set<Company>().Where(company=>company.IsActive)
            .OrderBy(company=>company.LegalName).Select(company=>new BusinessCompany(company.Id,company.LegalName)).ToArrayAsync(token);
        return new BusinessDashboardScope(companies.Where(company=>access.Allows("BusinessDashboard.View",company.Id)).ToArray(),
            access.CurrentCompanyId);
    },ct);

    public Task<BusinessDashboardData> LoadAsync(BusinessDashboardFilter filter,bool export,CancellationToken ct)=>
        ReadAsync(async (db,actor,token)=>
        {
            var company=await db.Set<Company>().SingleOrDefaultAsync(row=>row.Id==filter.Company && row.IsActive,token);
            var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,token);
            var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,filter.Company,token);
            bool Can(string grant)=>admin || grants!.Contains(grant);
            if(company is null || !Can("BusinessDashboard.View") || export && !Can("BusinessDashboard.Export"))
                throw new UnauthorizedAccessException("You do not have dashboard access for this company.");
            var settings=await SettingsStore.ReadCompanyAsync(db,company.Id,token);
            var years=await db.Set<FinancialYear>().Where(row=>row.CompanyId==company.Id)
                .OrderByDescending(row=>row.Start).ToArrayAsync(token);
            var now=DateTimeOffset.Now;
            var today=DateOnly.FromDateTime(now.LocalDateTime);
            var year=filter.Year is Guid requested?years.SingleOrDefault(row=>row.Id==requested):
                years.FirstOrDefault(row=>row.IsCurrent && row.Start<=today)??
                    years.FirstOrDefault(row=>row.Start<=today && row.End>=today);
            if(filter.Year.HasValue && year is null) throw new ArgumentException("Choose a financial year in the selected company.");
            var period=filter.Period.Length==0?settings.Get(SettingsRegistry.DashboardPeriod):filter.Period;
            var (from,to)=Range(period,filter,year,years,today);
            if(from>to || to>today || to.DayNumber-from.DayNumber>3660)
                throw new ArgumentException("Choose an ordered sales period through today, up to ten years.");
            var wallet=Can("CustomerLedger.View") && Can("CustomerLedger.ViewFinancials");
            var sales=Can("SalesInvoice.View") && Can("SalesInvoice.ViewFinancials") && settings.Get(SettingsRegistry.DashboardSales);
            var chequeAccess=Can("CustomerCheque.View") && settings.Get(SettingsRegistry.DashboardCheques);
            var metrics=new List<BusinessMetric>();
            var warnings=new List<string>();
            var advice=new List<BusinessAdvice>();
            var ageing=new List<BusinessMetric>();
            var chequeDays=settings.Get(SettingsRegistry.DashboardChequeDays);
            var months=settings.Get(SettingsRegistry.DashboardMonths);
            var minimum=settings.Get(SettingsRegistry.DashboardMinimum);
            var monthStart=new DateOnly(today.Year,today.Month,1);
            if(Can("CustomerRefund.View") && Can("CustomerRefund.Approve"))
            {
                var pendingRefunds=await db.Set<CustomerRefundDraft>().Where(row=>row.CompanyId==company.Id &&
                    !db.Set<CustomerPostedRefund>().Any(posted=>posted.CompanyId==company.Id && posted.DraftId==row.Id) &&
                    db.Set<CustomerRefundDecision>().Where(decision=>decision.DraftId==row.Id)
                        .OrderByDescending(decision=>decision.Version).Select(decision=>decision.State).FirstOrDefault()==RefundRequestStatus.Pending)
                    .CountAsync(token);
                metrics.Add(new("Refunds pending approval",null,pendingRefunds,Target:"approvals"));
            }
            if(Can("CustomerAdjustment.View") && Can("CustomerAdjustment.ViewApprovals"))
            {
                var pendingAdjustments=await db.Set<CustomerAdjustment>().Where(row=>row.CompanyId==company.Id &&
                    !db.Set<CustomerPostedAdjustment>().Any(posted=>posted.CompanyId==company.Id && posted.DraftId==row.Id) &&
                    db.Set<CustomerAdjustmentDecision>().Where(decision=>decision.DraftId==row.Id)
                        .OrderByDescending(decision=>decision.Version).Select(decision=>decision.State).FirstOrDefault()==RefundRequestStatus.Pending)
                    .CountAsync(token);
                metrics.Add(new("Adjustments pending approval",null,pendingAdjustments,Target:"approvals"));
            }
            var viewContact=Can("Customer.View");
            var customers=wallet || sales?await db.Set<Customer>().Where(row=>row.CompanyId==company.Id)
                .Select(row=>new {row.Id,row.Code,row.LegalName,Mobile=viewContact?row.Mobile:null,
                    City=db.Set<CustomerAddress>().Where(address=>address.CompanyId==company.Id && address.CustomerId==row.Id &&
                        address.IsActive && address.IsDefaultBilling).Select(address=>address.City).FirstOrDefault()})
                .ToDictionaryAsync(row=>row.Id,token):null;
            var cheques=chequeAccess?await ChequesAsync(db,company.Id,today,chequeDays,token):[];
            if(chequeAccess)
            {
                void ChequeMetric(string label,IEnumerable<BusinessCheque> source)
                {
                    var rows=source.ToArray();
                    metrics.Add(new(label,rows.Sum(row=>row.Amount),rows.Length,
                        rows.Length==0?null:$"Earliest cheque date {rows.Min(row=>row.Date):dd MMM yyyy}","cheques"));
                }
                ChequeMetric("Uncleared incoming cheques",cheques);
                ChequeMetric($"Upcoming cheques · {today:dd MMM}–{today.AddDays(chequeDays):dd MMM}",cheques.Where(row=>row.Days>=0 && row.Days<=chequeDays));
                ChequeMetric("Overdue deposit reminders",cheques.Where(row=>row.Days<0));
                var overdue=cheques.Where(row=>row.Days<0).ToArray();
                if(overdue.Length>0) advice.Add(new("High","Overdue incoming cheques",
                    $"{overdue.Length} pending cheques dated before {today:dd MMM yyyy}, face value {Money(overdue.Sum(row=>row.Amount))}.",
                    "Review deposit status in Incoming Cheques.","cheques"));
                var near=cheques.Count(row=>row.Days>=0 && row.Days<=chequeDays);
                if(near>0) advice.Add(new("Normal","Upcoming cheque dates",$"{near} pending cheques through {today.AddDays(chequeDays):dd MMM yyyy}.",
                    "Review the instruments due for deposit.","cheques"));
            }

            CustomerOutstandingStore.Projection? position=null;
            Payment[] payments=[];
            var paymentHistoryComplete=false;
            var followUp=new List<BusinessFollowUp>();
            if(wallet)
            {
                (position,_)=await new CustomerOutstandingStore(db,company.Id,actor.UserId).ProjectAsync(new(today),today,token);
                if(position is null) warnings.Add("Authoritative outstanding information is unavailable.");
                else
                {
                    var a=position.Ageing;
                    metrics.Add(new("Outstanding invoice receivables",Rupees(position.CompleteInvoiceMinor),Note:
                        position.CompleteInvoiceMinor.HasValue?null:$"Known subtotal {Money(a.KnownInvoiceMinor/100m)}",Target:"outstanding"));
                    metrics.Add(new("Overdue invoice receivables",position.CompleteInvoiceMinor.HasValue && a.KnownInvoiceCounts[AgeingBucket.UnknownDueDate]==0
                        ?a.Overdue/100m:null,Note:$"Known overdue {Money(a.Overdue/100m)}",Target:"outstanding"));
                    ageing.AddRange(a.Buckets.Select(item=>new BusinessMetric(item.Key switch
                    {
                        AgeingBucket.NotYetDue=>"Not yet due",AgeingBucket.Days0To30=>"0–30 days",
                        AgeingBucket.Days31To60=>"31–60 days",AgeingBucket.Days61To90=>"61–90 days",
                        AgeingBucket.Days90Plus=>"91+ days",_=>"Unknown due date"
                    },item.Value/100m,a.KnownInvoiceCounts[item.Key])));
                    ageing.Add(new("Due today (within 0–30)",a.DueToday/100m));
                    var incomplete=position.Customers.Count(row=>!row.HistoryComplete);
                    if(incomplete>0) warnings.Add($"{incomplete} customers have incomplete financial history. Known subtotals are shown where supported.");
                }
                payments=await PaymentsAsync(db,company.Id,today,token);
                var collect=new CustomerLedgerDashboardStore(db,company.Id,actor.UserId);
                var todayFunds=await collect.IncomingAsync(today,null,token);
                var monthFunds=await collect.IncomingAsync(today,null,token,monthStart);
                var allFunds=await collect.IncomingAsync(today,null,token,DateOnly.MinValue);
                paymentHistoryComplete=allFunds.UnresolvedMovements==0;
                metrics.Add(new("Net receipts today",Rupees(todayFunds.NetIncomingMinor),Target:"receipts"));
                metrics.Add(new("Net receipts this month",Rupees(monthFunds.NetIncomingMinor),Target:"receipts"));
                metrics.Add(new("Receipt reversals and cheque returns this month",
                    monthFunds.ReversalMinor is long reversed && monthFunds.ChequeReturnMinor is long returned?(reversed+returned)/100m:null,
                    Target:"receipts"));
                if(year is not null && year.Start<=today)
                {
                    var yearFunds=await collect.IncomingAsync(Min(year.End,today),null,token,year.Start);
                    metrics.Add(new("Net receipts in selected financial year",Rupees(yearFunds.NetIncomingMinor),Target:"receipts"));
                }
                if(monthFunds.UnresolvedMovements>0) warnings.Add("Some payment movements lack sufficient evidence. The net collection total is unavailable.");
                if(allFunds.UnresolvedMovements>0)
                    warnings.Add("Payment history is incomplete. Payment inactivity and per-customer payment dates are withheld.");
                if(position is not null && allFunds.UnresolvedMovements==0 && settings.Get(SettingsRegistry.DashboardFollow))
                {
                    var invoices=position.Invoices.ToLookup(row=>row.CustomerId);
                    var lastPayment=payments.Where(row=>row.Remaining>0).GroupBy(row=>row.Customer)
                        .ToDictionary(group=>group.Key,group=>group.OrderByDescending(row=>row.Date).ThenByDescending(row=>row.Id).First());
                    var pending=await PendingByCustomerAsync(db,company.Id,today,token);
                    var cutoff=today.AddMonths(-months);
                    foreach(var row in position.Customers)
                    {
                        if(!row.HistoryComplete || row.Measures.AuthoritativeBalance is not long balance || balance<=minimum*100L) continue;
                        var issued=invoices[row.Id].ToArray();
                        var open=issued.Where(invoice=>invoice.OutstandingMinor>0).ToArray();
                        var oldest=open.MinBy(invoice=>invoice.InvoiceDate);
                        var payment=lastPayment.GetValueOrDefault(row.Id);
                        var basis=payment?.Date??oldest?.InvoiceDate;
                        if(basis is null || basis>=cutoff) continue;
                        var due=open.Where(invoice=>invoice.DueDate.HasValue).MinBy(invoice=>invoice.DueDate)?.DueDate;
                        var overdue=row.Ageing.KnownInvoiceCounts[AgeingBucket.UnknownDueDate]==0?row.Ageing.Overdue/100m:(decimal?)null;
                        customers!.TryGetValue(row.Id,out var party);
                        followUp.Add(new(row.Id,row.Code,row.Name,party?.Mobile,party?.City,balance/100m,overdue,
                            payment?.Date,payment?.Remaining/100m,today.DayNumber-basis.Value.DayNumber,
                            issued.MaxBy(invoice=>invoice.InvoiceDate)?.InvoiceDate,oldest?.InvoiceDate,
                            chequeAccess?pending.GetValueOrDefault(row.Id)/100m:null,Rupees(row.Measures.CurrentRefundableAdvance),
                            due<today?"Overdue":"Follow up"));
                    }
                    metrics.Add(new("Customers requiring follow-up",null,followUp.Count,Target:"follow-up"));
                    if(followUp.Count>0) advice.Add(new("High","Payment follow-up",
                        $"{followUp.Count} customers have {Money(followUp.Sum(row=>row.Balance))} in authoritative balances and no qualifying payment in {months} calendar months.",
                        "Review the follow-up list and customer ledger.","follow-up"));
                }
                if(allFunds.UnresolvedMovements>0) payments=[];
            }
            var ranked=followUp.OrderByDescending(row=>row.Balance).ThenBy(row=>row.Code,StringComparer.Ordinal).ToArray();
            var followOrder=settings.Get(SettingsRegistry.DashboardSort);
            ranked=followOrder switch
            {
                "Longest inactivity"=>ranked.OrderByDescending(row=>row.Days).ToArray(),
                "Oldest overdue"=>ranked.OrderBy(row=>row.Priority!="Overdue").ThenBy(row=>row.OldestInvoice??DateOnly.MaxValue).ToArray(),
                "Customer"=>ranked.OrderBy(row=>row.Customer,StringComparer.CurrentCultureIgnoreCase).ToArray(),_=>ranked
            };
            var analytics=sales?await SalesAsync(db,company.Id,year,today,from,to,settings,position,payments,wallet,paymentHistoryComplete,
                metrics,warnings,advice,token):new SalesAnalytics([],[],[],[],[],[]);
            var displayedCheques=export?cheques.Take(10001).ToArray():cheques.Take(200)
                .Concat(cheques.Where(row=>row.Days>=0 && row.Days<=chequeDays).Take(200)).Distinct().ToArray();
            return new BusinessDashboardData(company.LegalName,company.Id,year?.Id,
                years.Select(row=>new SalesChoice(row.Id,row.Code,From:row.Start,To:row.End)).ToArray(),today,from,to,now,
                metrics,displayedCheques,export?ranked:ranked.Take(settings.Get(SettingsRegistry.DashboardRows)).ToArray(),
                analytics.Products,analytics.QuantityProducts,analytics.Buyers,analytics.Inactive,analytics.Daily,analytics.Monthly,advice,warnings,ageing,
                followUp.Count,chequeDays,months,minimum,settings.Get(SettingsRegistry.DashboardRefresh),Can("BusinessDashboard.Export"));
        },ct);

    private static async Task<BusinessCheque[]> ChequesAsync(BillingDbContext db,Guid company,DateOnly today,int days,CancellationToken ct)
    {
        var rows=await Pending(db,company,today)
            .Join(db.Set<Customer>().Where(row=>row.CompanyId==company),row=>row.Customer,customer=>customer.Id,
                (row,customer)=>new {row,customer.Code,customer.LegalName})
            .OrderBy(row=>row.row.Date).ThenBy(row=>row.row.Id).ToArrayAsync(ct);
        return rows.Select(item=>
        {
            var delta=item.row.Date.DayNumber-today.DayNumber;
            return new BusinessCheque(item.Code,item.LegalName,item.row.Number,item.row.Bank,item.row.Date,item.row.Minor/100m,
                "Pending",delta,item.row.Receipt,delta switch
                { <0=>"Overdue deposit reminder",0=>"Due today",1=>"Due tomorrow",_ when delta<=days=>"Upcoming",_=>"Outside alert window"});
        }).ToArray();
    }

    private sealed class PendingCheque
    {
        public Guid Id {get;init;}
        public Guid Customer {get;init;}
        public DateOnly Date {get;init;}
        public string Number {get;init;}="";
        public string Bank {get;init;}="";
        public long Minor {get;init;}
        public string Receipt {get;init;}="";
    }
    private static IQueryable<PendingCheque> Pending(BillingDbContext db,Guid company,DateOnly today)=>
        from payment in db.Set<CustomerReceiptPayment>()
        join receipt in db.Set<CustomerReceipt>() on new {payment.CompanyId,Id=payment.ReceiptId} equals new {receipt.CompanyId,Id=receipt.DraftId}
        where payment.CompanyId==company && payment.Mode=="Cheque" && payment.RecognitionPolicy=="AfterClearance" &&
            payment.ChequeDate!=null && receipt.Date<=today && !db.Set<ChequeEvent>().Any(row=>
                row.CompanyId==company && row.PaymentId==payment.Id && row.EffectiveDate<=today)
        select new PendingCheque {Id=payment.Id,Customer=receipt.CustomerId,Date=payment.ChequeDate!.Value,
            Number=payment.ChequeNumber,Bank=payment.Account,Minor=payment.AmountMinor,Receipt=receipt.Number};

    private static Task<Dictionary<Guid,long>> PendingByCustomerAsync(BillingDbContext db,Guid company,DateOnly today,CancellationToken ct)=>
        Pending(db,company,today).GroupBy(row=>row.Customer).Select(group=>new {group.Key,Total=group.Sum(row=>row.Minor)})
            .ToDictionaryAsync(row=>row.Key,row=>row.Total,ct);

    private sealed record Payment(Guid Id,Guid Customer,DateOnly Date,string Mode,long Gross,long Remaining);
    private static async Task<Payment[]> PaymentsAsync(BillingDbContext db,Guid company,DateOnly today,CancellationToken ct)
    {
        var ledger=db.Set<CustomerLedgerEntry>().Where(row=>row.CompanyId==company && row.EffectiveDate<=today);
        var rows=await (from entry in ledger
            where (entry.Source=="ReceiptPayment" || entry.Source=="ChequeClearance") && entry.OriginalId==null &&
                entry.CreditMinor>0 && entry.DebitMinor==0
            join clearance in db.Set<ChequeEvent>().Where(row=>row.CompanyId==company && row.Kind=="Cleared" && row.Step==1)
                on entry.DocumentId equals clearance.Id into events
            from clearance in events.DefaultIfEmpty()
            join payment in db.Set<CustomerReceiptPayment>().Where(row=>row.CompanyId==company)
                on (entry.Source=="ReceiptPayment"?entry.DocumentId:clearance.PaymentId) equals payment.Id
            join receipt in db.Set<CustomerReceipt>().Where(row=>row.CompanyId==company) on payment.ReceiptId equals receipt.DraftId
            where receipt.CustomerId==entry.CustomerId && receipt.Number==entry.Reference &&
                receipt.Date<=entry.EffectiveDate && payment.AmountMinor==entry.CreditMinor &&
                (entry.Source=="ReceiptPayment"?payment.RecognitionPolicy=="EffectiveDate" && payment.EffectiveDate==entry.EffectiveDate &&
                    (payment.Mode=="Cash" || payment.Mode=="Bank Transfer" || payment.Mode=="UPI" || payment.Mode=="Card"):
                    payment.Mode=="Cheque" && payment.RecognitionPolicy=="AfterClearance" && clearance.EffectiveDate==entry.EffectiveDate &&
                    payment.ChequeDate<=entry.EffectiveDate && payment.EffectiveDate<=entry.EffectiveDate)
            select new {entry.Id,entry.CustomerId,entry.EffectiveDate,payment.Mode,entry.CreditMinor,
                Offset=ledger.Where(other=>other.OriginalId==entry.Id && other.CustomerId==entry.CustomerId &&
                    (other.Source=="ReceiptPaymentReversal" || other.Source=="ChequeReturn"))
                    .Sum(other=>other.DebitMinor)}).ToArrayAsync(ct);
        return rows.Where(row=>row.Offset>=0 && row.Offset<=row.CreditMinor).Select(row=>
            new Payment(row.Id,row.CustomerId,row.EffectiveDate,row.Mode,row.CreditMinor,row.CreditMinor-row.Offset)).ToArray();
    }

    private sealed record SalesAnalytics(BusinessProduct[] Products,BusinessProduct[] QuantityProducts,BusinessBuyer[] Buyers,BusinessProduct[] Inactive,
        BusinessTrend[] Daily,BusinessTrend[] Monthly);

    private sealed class ProductTotals(string code,string name)
    {
        internal string Code {get;}=code;
        internal string Name {get;}=name;
        internal decimal Quantity,Net,Previous;
        internal int Invoices;
        internal Guid LastInvoice;
        internal readonly HashSet<Guid> Customers=[];
    }

    private sealed class BuyerTotals(string name)
    {
        internal string Name {get;}=name;
        internal decimal Net,Gross,Previous;
        internal int Count;
        internal DateOnly Last;
    }

    private static async Task<SalesAnalytics> SalesAsync(BillingDbContext db,Guid company,FinancialYear? year,
        DateOnly today,DateOnly from,DateOnly to,ResolvedSettings settings,CustomerOutstandingStore.Projection? position,
        Payment[] payments,bool wallet,bool paymentHistoryComplete,List<BusinessMetric> metrics,List<string> warnings,
        List<BusinessAdvice> advice,CancellationToken ct)
    {
        var comparisonEnd=from==DateOnly.MinValue?DateOnly.MinValue:from.AddDays(-1);
        var comparisonStart=comparisonEnd.AddDays(-Math.Min(comparisonEnd.DayNumber,to.DayNumber-from.DayNumber));
        var activityDays=settings.Get(SettingsRegistry.DashboardProductDays);
        var inactiveCutoff=today.AddDays(-activityDays);
        var customerCutoff=today.AddDays(-settings.Get(SettingsRegistry.DashboardCustomerDays));
        var monthStart=new DateOnly(today.Year,today.Month,1);
        var previousMonth=monthStart.AddMonths(-1);
        var previousMtdEnd=Min(previousMonth.AddDays(today.Day-1),monthStart.AddDays(-1));
        var comparableCurrentEnd=monthStart.AddDays(previousMtdEnd.DayNumber-previousMonth.DayNumber);
        var sales=db.Set<SalesInvoice>().Where(invoice=>invoice.CompanyId==company && invoice.FinalizedUtc!=null &&
            invoice.LedgerId!=null && invoice.CustomerId!=null && invoice.Date<=today &&
            db.Set<DocumentNumberLedger>().Any(number=>number.CompanyId==company && number.Id==invoice.LedgerId && number.Status=="Issued"));
        var ledger=db.Set<CustomerLedgerEntry>().Where(entry=>entry.CompanyId==company && entry.Source=="Invoice" &&
            entry.EffectiveDate<=today && entry.OriginalId==null && entry.DebitMinor>0 && entry.CreditMinor==0);
        var excluded=await sales.CountAsync(invoice=>!ledger.Any(entry=>entry.DocumentId==invoice.Id && entry.CustomerId==invoice.CustomerId),ct);
        if(excluded>0) warnings.Add($"{excluded} issued invoices without ledger recognition are excluded from operational sales.");
        warnings.Add("Profitability and stock advice are unavailable without reliable historical costs or inventory balances.");
        var partyCodes=await db.Set<Customer>().Where(row=>row.CompanyId==company).Select(row=>new {row.Id,row.Code})
            .ToDictionaryAsync(row=>row.Id,row=>row.Code,ct);
        var catalog=await db.Set<Product>().Where(row=>row.CompanyId==company && row.Active)
            .Select(row=>new {row.Id,row.Code,row.Name,row.BaseUnit,row.CreatedUtc,
                Category=db.Set<ProductCategory>().Where(category=>category.CompanyId==company && category.Id==row.CategoryId)
                    .Select(category=>category.Name).FirstOrDefault()}).ToArrayAsync(ct);
        var categories=catalog.ToDictionary(row=>row.Id,row=>row.Category);
        var products=new Dictionary<(Guid Id,string Unit,decimal Factor),ProductTotals>();
        var buyers=new Dictionary<Guid,BuyerTotals>();
        var lastProduct=new Dictionary<Guid,DateOnly>();
        var lastBuyer=new Dictionary<Guid,DateOnly>();
        var daily=new SortedDictionary<DateOnly,decimal>();
        var monthly=new SortedDictionary<string,decimal>(StringComparer.Ordinal);
        var collectionDays=new Dictionary<DateOnly,long>();
        decimal net=0,gross=0,salesToday=0,salesMonth=0,salesComparableMtd=0,salesPreviousMtd=0,salesYear=0;
        var count=0;
        var invalidInvoice=0;
        var invalidDetails=0;
        var query=from invoice in sales
            join entry in ledger on new {Id=invoice.Id,Customer=invoice.CustomerId}
                equals new {Id=entry.DocumentId,Customer=(Guid?)entry.CustomerId}
            join snapshot in db.Set<InvoiceSnapshot>().Where(snapshot=>snapshot.CompanyId==company)
                on invoice.LedgerId equals (Guid?)snapshot.LedgerId into snapshots
            from snapshot in snapshots.DefaultIfEmpty()
            select new {invoice.Id,invoice.Date,Customer=invoice.CustomerId!.Value,invoice.CustomerName,
                invoice.FinancialYearId,invoice.Taxable,invoice.Total,entry.DebitMinor,snapshot.SnapshotJson};
        await foreach(var row in query.AsAsyncEnumerable().WithCancellation(ct))
        {
            if(row.DebitMinor/100m!=row.Total) {invalidInvoice++;continue;}
            var date=row.Date;
            if(date==today) salesToday+=row.Taxable;
            if(date>=monthStart) salesMonth+=row.Taxable;
            if(date>=monthStart && date<=comparableCurrentEnd) salesComparableMtd+=row.Taxable;
            if(date>=previousMonth && date<=previousMtdEnd) salesPreviousMtd+=row.Taxable;
            if(row.FinancialYearId==year?.Id && year is not null && date>=year.Start && date<=year.End) salesYear+=row.Taxable;
            var current=date>=from && date<=to;
            var comparison=date>=comparisonStart && date<=comparisonEnd;
            if(date>lastBuyer.GetValueOrDefault(row.Customer)) lastBuyer[row.Customer]=date;
            if(current || comparison)
            {
                if(!buyers.TryGetValue(row.Customer,out var buyer)) buyers.Add(row.Customer,buyer=new(row.CustomerName));
                if(current)
                {
                    buyer.Count++;buyer.Net+=row.Taxable;buyer.Gross+=row.Total;if(date>buyer.Last) buyer.Last=date;
                }
                else buyer.Previous+=row.Taxable;
            }
            if(current)
            {
                count++;net+=row.Taxable;gross+=row.Total;
                daily[date]=daily.GetValueOrDefault(date)+row.Taxable;
                var key=date.ToString("yyyy-MM",CultureInfo.InvariantCulture);
                monthly[key]=monthly.GetValueOrDefault(key)+row.Taxable;
            }
            SalesInvoiceSnapshot? data=null;
            try
            {
                if(!string.IsNullOrWhiteSpace(row.SnapshotJson))
                    data=JsonSerializer.Deserialize<SalesInvoiceSnapshot>(row.SnapshotJson);
            }
            catch(JsonException) { }
            if(data?.Lines is not {Count:>0} lines || data.Customer?.CustomerId!=row.Customer) {invalidDetails++;continue;}
            foreach(var line in lines)
            {
                var product=line.Product;
                if(product.CompanyId!=company || product.ProductId==Guid.Empty || product.Currency!="INR" || product.Factor<=0)
                {invalidDetails++;continue;}
                if(date>lastProduct.GetValueOrDefault(product.ProductId)) lastProduct[product.ProductId]=date;
                if(!current && !comparison) continue;
                var key=(product.ProductId,product.Unit,product.Factor);
                if(!products.TryGetValue(key,out var totals)) products.Add(key,totals=new(product.Code,product.Name));
                if(current)
                {
                    totals.Quantity+=line.Input.Quantity;
                    totals.Net+=line.Amounts.Taxable;
                    if(totals.LastInvoice!=row.Id){totals.Invoices++;totals.LastInvoice=row.Id;}
                    totals.Customers.Add(row.Customer);
                }
                else totals.Previous+=line.Amounts.Taxable;
            }
        }
        if(invalidInvoice>0) warnings.Add($"{invalidInvoice} invoices with inconsistent recognition were excluded from sales totals.");
        if(invalidDetails>0) warnings.Add($"{invalidDetails} recognized invoice snapshots were unavailable or incomplete. Product rankings and inactivity coverage may be incomplete.");
        metrics.Add(new("Sales today · taxable",salesToday,Target:"sales"));
        metrics.Add(new("Sales this month · taxable",salesMonth,Note:GrowthLabel(salesComparableMtd,salesPreviousMtd),Target:"sales"));
        metrics.Add(new("Sales in selected financial year · taxable",year is null?null:salesYear,Target:"sales"));
        metrics.Add(new("Finalized recognized invoices in period",gross,count,"Amount includes GST.","sales"));
        metrics.Add(new("Net taxable sales in period",net,Target:"sales"));
        if(wallet)
        {
            var funds=await new CustomerLedgerDashboardStore(db,company,Guid.Empty).IncomingAsync(to,null,ct,from);
            metrics.Add(new("Net receipts to billed sales",null,Note:funds.NetIncomingMinor is long amount && gross>0
                ?$"{amount/100m/gross:P1} · Period cash-collection indicator; receipts can relate to earlier invoices."
                :"Unavailable for the selected period.",Target:"receipts"));
            foreach(var group in payments.Where(row=>row.Date>=from && row.Date<=to).GroupBy(row=>row.Mode))
                metrics.Add(new($"{group.Key} retained from recognized payments",group.Sum(row=>row.Remaining)/100m,
                    Note:"Recognition date in analysis period; reversals through business date.",Target:"receipts"));
            if(funds.UnresolvedMovements==0)
            {
                // The authoritative movement projection validates both source and ledger sides.
                // Only when that complete check passes may the same recognition types be grouped by effective date.
                collectionDays=await db.Set<CustomerLedgerEntry>().Where(row=>row.CompanyId==company &&
                       row.EffectiveDate>=from && row.EffectiveDate<=to &&
                       (row.Source=="ReceiptPayment" || row.Source=="ChequeClearance" ||
                        row.Source=="ReceiptPaymentReversal" || row.Source=="ChequeReturn"))
                   .GroupBy(row=>row.EffectiveDate).Select(group=>new {group.Key,
                       Minor=group.Sum(row=>row.CreditMinor)-group.Sum(row=>row.DebitMinor)})
                   .ToDictionaryAsync(row=>row.Key,row=>row.Minor,ct);
            }
        }
        var positions=position?.Customers.ToDictionary(row=>row.Id);
        var paymentGroups=payments.GroupBy(row=>row.Customer).ToDictionary(group=>group.Key,group=>new
        {
            Period=group.Where(row=>row.Date>=from && row.Date<=to).Sum(row=>row.Remaining),
            Last=group.Where(row=>row.Remaining>0).Select(row=>(DateOnly?)row.Date).Max()
        });
        var buyerRows=buyers.Where(pair=>pair.Value.Count>0).OrderByDescending(pair=>pair.Value.Net)
            .ThenBy(pair=>pair.Key).Select(pair=>
        {
            var entry=pair.Value;
            var current=positions?.GetValueOrDefault(pair.Key);
            var payment=paymentGroups.GetValueOrDefault(pair.Key);
            return new BusinessBuyer(pair.Key,partyCodes.GetValueOrDefault(pair.Key,""),entry.Name,entry.Count,entry.Net,entry.Gross,
                paymentHistoryComplete && current?.HistoryComplete==true?(payment?.Period??0)/100m:null,
                Rupees(current?.Measures.AuthoritativeBalance),current?.HistoryComplete==true &&
                current.Ageing.KnownInvoiceCounts[AgeingBucket.UnknownDueDate]==0?current.Ageing.Overdue/100m:null,
                entry.Last,current?.HistoryComplete==true?payment?.Last:null,net>0?entry.Net/net:null,entry.Previous);
        }).ToArray();
        if(net>0 && buyerRows.Length>0)
        {
            var largest=buyerRows[0].Net/net;
            var topFive=buyerRows.Take(5).Sum(row=>row.Net)/net;
            var topTen=buyerRows.Take(10).Sum(row=>row.Net)/net;
            if(largest*100>settings.Get(SettingsRegistry.DashboardSingle) || topFive*100>settings.Get(SettingsRegistry.DashboardTopFive))
                advice.Add(new("Normal","Customer concentration",$"Largest buyer {largest:P1}, top 5 {topFive:P1}, top 10 {topTen:P1} of recognized net sales in the selected period.",
                    "Review buyer rankings.","buyers"));
            metrics.Add(new("Customer concentration",null,Note:$"Largest {largest:P1} · Top 5 {topFive:P1} · Top 10 {topTen:P1}",Target:"buyers"));
        }
        if(salesPreviousMtd>salesComparableMtd)
            advice.Add(new("Normal","Month-to-date sales declined",GrowthLabel(salesComparableMtd,salesPreviousMtd),
                "Review the comparable month-to-date sales trend.","sales"));
        var inactiveBuyerCount=lastBuyer.Count(row=>row.Value<customerCutoff);
        if(inactiveBuyerCount>0) advice.Add(new("Normal","Inactive buyers",$"{inactiveBuyerCount} prior buyers have no recognized invoice since {customerCutoff:dd MMM yyyy}.",
            "Review the customer sales history.","buyers"));
        var unitVariants=products.Keys.ToLookup(key=>(key.Id,key.Unit));
        var productRows=products.Where(pair=>pair.Value.Invoices>0).Select(pair=>
        {
            var entry=pair.Value;
            var unit=unitVariants[(pair.Key.Id,pair.Key.Unit)].Count()>1
                ?$"{pair.Key.Unit} (factor {pair.Key.Factor:G29})":pair.Key.Unit;
            return new BusinessProduct(pair.Key.Id,entry.Code,entry.Name,categories.GetValueOrDefault(pair.Key.Id),unit,
                entry.Quantity,entry.Net,entry.Invoices,entry.Customers.Count,entry.Quantity>0?entry.Net/entry.Quantity:null,
                net>0?entry.Net/net:null,entry.Previous,entry.Previous>0?(entry.Net-entry.Previous)/entry.Previous:null,
                lastProduct.GetValueOrDefault(pair.Key.Id));
        }).OrderByDescending(row=>row.Value).ThenBy(row=>row.Code,StringComparer.Ordinal).ThenBy(row=>row.Unit,StringComparer.Ordinal).ToArray();
        var inactive=invalidDetails==0?catalog.Where(row=>DateOnly.FromDateTime(row.CreatedUtc.ToLocalTime())<=inactiveCutoff &&
            lastProduct.GetValueOrDefault(row.Id)<inactiveCutoff)
            .OrderBy(row=>lastProduct.GetValueOrDefault(row.Id)).ThenBy(row=>row.Code).Take(1000)
            .Select(row=>new BusinessProduct(row.Id,row.Code,row.Name,row.Category,row.BaseUnit,0,0,0,0,null,null,0,null,
                lastProduct.TryGetValue(row.Id,out var day)?day:null)).ToArray():[];
        if(productRows.FirstOrDefault() is { } leader && leader.Value>0)
            advice.Add(new("Normal","Top-selling product",$"{leader.Product} recorded {Money(leader.Value)} in taxable sales in the selected period.",
                "Review the sales-by-value ranking.","products"));
        if(inactive.Length>0)
            advice.Add(new("Normal","Products with no recent recognized sales",$"{inactive.Length} listed products have no recognized sales in {activityDays} days.",
                "Review product sales activity.","inactive"));
        var productLimit=int.Parse(settings.Get(SettingsRegistry.DashboardProducts),CultureInfo.InvariantCulture);
        var buyerLimit=int.Parse(settings.Get(SettingsRegistry.DashboardBuyers),CultureInfo.InvariantCulture);
        return new(productRows.Take(productLimit).ToArray(),
            productRows.GroupBy(row=>row.Unit).OrderBy(group=>group.Key,StringComparer.Ordinal)
                .SelectMany(group=>group.OrderByDescending(row=>row.Quantity).ThenBy(row=>row.Code).Take(productLimit)).Take(500).ToArray(),
            buyerRows.Take(buyerLimit).ToArray(),inactive,
            daily.Keys.Concat(collectionDays.Keys).Distinct().Order().Select(day=>
                new BusinessTrend(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    daily.GetValueOrDefault(day),collectionDays.TryGetValue(day,out var amount)?amount/100m:null)).ToArray(),
            monthly.Select(item=>new BusinessTrend(item.Key,item.Value)).ToArray());
    }

    private static string GrowthLabel(decimal current,decimal previous)=>previous>0
        ?$"{(current-previous)/previous:+0.0%;-0.0%;0.0%} versus comparable previous month-to-date"
        :current>0?"New sales · previous comparable period was zero":"No comparable sales";

    private static (DateOnly From,DateOnly To) Range(string period,BusinessDashboardFilter filter,
        FinancialYear? year,FinancialYear[] years,DateOnly today)
    {
        var month=new DateOnly(today.Year,today.Month,1);
        var priorYear=year is null?null:years.FirstOrDefault(row=>row.End<year.Start);
        return period switch
        {
            "Today"=>(today,today),"Yesterday"=>(today.AddDays(-1),today.AddDays(-1)),
            "This month"=>(month,today),"Previous month"=>(month.AddMonths(-1),month.AddDays(-1)),
            "Last 30 days"=>(today.AddDays(-29),today),"Last 90 days"=>(today.AddDays(-89),today),
            "Last 12 months"=>(today.AddMonths(-12).AddDays(1),today),
            "Current financial year" when year is not null=>(year.Start,Min(year.End,today)),
            "Current financial year" when year is null=>(today,today),
            "Previous financial year" when priorYear is not null=>(priorYear.Start,Min(priorYear.End,today)),
            "Custom" when filter.From.HasValue && filter.To.HasValue=>(filter.From.Value,filter.To.Value),
            _=>throw new ArgumentException("Choose available financial-year dates or enter a custom range.")
        };
    }
    private static DateOnly Min(DateOnly a,DateOnly b)=>a<b?a:b;
    private static decimal? Rupees(long? minor)=>minor/100m;
    private static string Money(decimal amount)=>"₹"+amount.ToString("N2",CultureInfo.GetCultureInfo("en-IN"));
}
