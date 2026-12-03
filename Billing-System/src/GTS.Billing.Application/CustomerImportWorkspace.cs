namespace GTS.Billing.Application;

public sealed record CustomerImportScope(CustomerCompanyContext Company,bool Ready,bool Insert,bool Update,
    bool Resolve,bool History,bool Export);

public interface ICustomerImportWorkspaceReader
{
    Task<IReadOnlyList<CustomerImportScope>> ScopesAsync(AuthenticatedIdentity actor,CancellationToken ct);
    Task<CustomerImportExecutionResult> LookupAsync(Guid company,Guid operation,AuthenticatedIdentity actor,CancellationToken ct);
}

public sealed class CustomerImportWorkspaceService(AuthenticationService authentication,IApplicationOperationCoordinator operations,
    ICustomerImportWorkspaceReader reader)
{
    public Task<IReadOnlyList<CustomerImportScope>> ScopesAsync(CancellationToken ct) =>
        Read(reader.ScopesAsync,Array.Empty<CustomerImportScope>(),ct);

    public Task<CustomerImportExecutionResult> LookupAsync(Guid company,Guid operation,CancellationToken ct) =>
        Read((actor,token)=>reader.LookupAsync(company,operation,actor,token),
            new CustomerImportExecutionResult(CustomerImportExecutionStatus.SessionRequired),ct);

    private async Task<T> Read<T>(Func<AuthenticatedIdentity,CancellationToken,Task<T>> read,T unavailable,CancellationToken ct)
    {
        var result=unavailable;
        try
        {
            await operations.RunAsync(async token=>
                result=await authentication.RunAuthenticatedAsync(actor=>read(actor,token),token),ct);
        }
        catch(UnauthorizedAccessException){return unavailable;}
        return result;
    }
}
