namespace GTS.Billing.Domain;

public sealed class RefundAdjustmentDocumentIdentity
{
    public Guid NumberLedgerId { get; set; }
    public Guid CompanyId { get; set; }
    public string CompanyLegalName { get; set; }="";
    public string CompanyDisplayName { get; set; }="";
    public string CompanyAddress { get; set; }="";
    public string Registration { get; set; }="";
    public string CustomerName { get; set; }="";
    public string CustomerCode { get; set; }="";
    public string CustomerAddress { get; set; }="";
    public string DocumentJson { get; set; }="";
    public byte[]? Logo { get; set; }
}
