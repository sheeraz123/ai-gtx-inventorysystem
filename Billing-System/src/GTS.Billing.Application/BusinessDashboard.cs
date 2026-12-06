namespace GTS.Billing.Application;

public sealed record BusinessDashboardFilter(Guid Company,Guid? Year,string Period,DateOnly? From=null,DateOnly? To=null);
public sealed record BusinessDashboardScope(IReadOnlyList<BusinessCompany> Companies,Guid? CurrentCompany);
public sealed record BusinessCompany(Guid Id,string Name);
public sealed record BusinessMetric(string Label,decimal? Amount,int? Count=null,string? Note=null,string? Target=null);
public sealed record BusinessCheque(string CustomerCode,string Customer,string Number,string Bank,DateOnly Date,decimal Amount,
    string Status,int Days,string Receipt,string Alert);
public sealed record BusinessFollowUp(Guid Id,string Code,string Customer,string? Mobile,string? City,decimal Balance,
    decimal? Overdue,DateOnly? LastPayment,decimal? PaymentAmount,int Days,DateOnly? LastInvoice,DateOnly? OldestInvoice,
    decimal? Pending,decimal? Advance,string Priority);
public sealed record BusinessProduct(Guid Id,string Code,string Product,string? Category,string Unit,decimal Quantity,
    decimal Value,int Invoices,int Buyers,decimal? AveragePrice,decimal? Contribution,decimal Previous,decimal? Growth,DateOnly? LastSale);
public sealed record BusinessBuyer(Guid Id,string Code,string Customer,int Invoices,decimal Net,decimal Gross,
    decimal? Payments,decimal? Outstanding,decimal? Overdue,DateOnly LastInvoice,DateOnly? LastPayment,decimal? Contribution,decimal Previous);
public sealed record BusinessTrend(string Period,decimal NetSales,decimal? Collections=null);
public sealed record BusinessAdvice(string Severity,string Title,string Reason,string Action,string Target);
public sealed record BusinessDashboardData(string Company,Guid CompanyId,Guid? YearId,IReadOnlyList<SalesChoice> Years,
    DateOnly Today,DateOnly From,DateOnly To,DateTimeOffset Refreshed,
    IReadOnlyList<BusinessMetric> Metrics,IReadOnlyList<BusinessCheque> Cheques,
    IReadOnlyList<BusinessFollowUp> FollowUp,IReadOnlyList<BusinessProduct> Products,IReadOnlyList<BusinessProduct> QuantityProducts,IReadOnlyList<BusinessBuyer> Buyers,
    IReadOnlyList<BusinessProduct> Inactive,IReadOnlyList<BusinessTrend> Daily,IReadOnlyList<BusinessTrend> Monthly,
    IReadOnlyList<BusinessAdvice> Advice,IReadOnlyList<string> Warnings,IReadOnlyList<BusinessMetric> Ageing,
    int FollowUpCount,int ChequeDays,int InactiveMonths,int MinimumRupees,int RefreshMinutes,bool CanExport);
