namespace GTS.Billing.Domain;

public sealed class ReceiptDocumentIdentity
{
    public Guid ReceiptId {get;set;}
    public Guid CompanyId {get;set;}
    public string CompanyName {get;set;}="";
    public string CompanyAddress {get;set;}="";
    public string Registration {get;set;}="";
    public string CustomerName {get;set;}="";
    public string CustomerCode {get;set;}="";
    public string CustomerAddress {get;set;}="";
    public byte[]? Logo {get;set;}
}
