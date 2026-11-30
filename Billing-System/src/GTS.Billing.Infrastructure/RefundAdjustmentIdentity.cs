using System.Text.Json;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class RefundAdjustmentIdentity
{
    internal static async Task StageAsync(BillingDbContext db,Company company,Guid draftId,Guid customerId,
        DocumentNumberLedger number,object document,CancellationToken ct)
    {
        var parties=await ReceiptHistoryStore.CapturePartiesAsync(db,company,draftId,customerId,number.GstRegistrationId,ct,useReceiptLogoPreference:false);
        db.Add(new RefundAdjustmentDocumentIdentity
        {
            NumberLedgerId=number.Id,CompanyId=company.Id,CompanyLegalName=company.LegalName,
            CompanyDisplayName=parties.CompanyName,CompanyAddress=parties.CompanyAddress,
            Registration=parties.Registration,CustomerName=parties.CustomerName,CustomerCode=parties.CustomerCode,
            CustomerAddress=parties.CustomerAddress,Logo=parties.Logo,DocumentJson=JsonSerializer.Serialize(document)
        });
    }

    internal static string Mask(string value)=>value.Length==0?"":value.Length<=4?"••••":"••••"+value[^4..];

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<CustomerRefundDraft>().HasIndex(x=>new{x.CompanyId,x.RequestDate}).HasDatabaseName("IX_CustomerRefundDrafts_HistoryDate");
        model.Entity<CustomerAdjustment>().HasIndex(x=>new{x.CompanyId,x.EffectiveDate}).HasDatabaseName("IX_CustomerAdjustments_HistoryDate");
        model.Entity<CustomerPostedRefund>().HasIndex(x=>new{x.CompanyId,x.PostedUtc}).HasDatabaseName("IX_CustomerPostedRefunds_HistoryDate");
        model.Entity<CustomerPostedAdjustment>().HasIndex(x=>new{x.CompanyId,x.PostedUtc}).HasDatabaseName("IX_CustomerPostedAdjustments_HistoryDate");
        var identity=model.Entity<RefundAdjustmentDocumentIdentity>();
        identity.HasKey(x=>x.NumberLedgerId);
        identity.HasIndex(x=>x.CompanyId);
        identity.HasOne<DocumentNumberLedger>().WithMany().HasForeignKey(x=>x.NumberLedgerId).OnDelete(DeleteBehavior.Restrict);
        identity.ToTable("RefundAdjustmentDocumentIdentities",table=>
        {
            table.HasTrigger("RefundAdjustmentIdentity_NoUpdate");
            table.HasTrigger("RefundAdjustmentIdentity_NoDelete");
            table.HasTrigger("RefundAdjustmentIdentity_Validate");
        });
    }
}
