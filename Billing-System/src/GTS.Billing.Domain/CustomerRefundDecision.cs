namespace GTS.Billing.Domain;

public sealed class CustomerRefundDecision
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public long Version { get; set; }
    public string Action { get; set; }="";
    public string State { get; set; }="";
    public string Reason { get; set; }="";
    public string SnapshotJson { get; set; }="";
    public Guid ActorId { get; set; }
    public DateTime PostedUtc { get; set; }
}
