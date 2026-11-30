using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace GTS.Billing.Infrastructure;

// The registry uses explicit SQL because primary claims are owned by database triggers,
// not by EF's change tracker.
internal sealed class OutgoingRefundIdentityStore(BillingDbContext db, Guid company, Guid actor)
{
    internal sealed class Account
    {
        public Guid Id { get; set; }
        public string Issuer { get; set; }="";
        public string AccountToken { get; set; }="";
        public string MaskedLabel { get; set; }="";
        public bool IssuerWide { get; set; }
        public Guid? CompanyBankAccountId { get; set; }
    }

    internal sealed record Identity(Account Account,string Namespace,string Value,string Evidence,string Original)
    {
        internal string Key=>CustomerAllocationStore.Fingerprint(new[]{"OUTGOING_REFUND_V1",Namespace,Value});
    }

    internal async Task<CustomerLedgerResult> OptionsAsync(bool admin,CancellationToken ct)
    {
        var accounts=await db.Database.SqlQuery<OutgoingRefundAccountChoice>($"""
            SELECT a.Id,a.Issuer,a.MaskedLabel,l.Alias,
                   CASE WHEN a.CompanyBankAccountId IS NULL THEN 0 ELSE 1 END AS BankLinked,a.IssuerWide
            FROM OutgoingRefundAccounts a JOIN OutgoingRefundAliases l ON l.CompanyId=a.CompanyId AND l.AccountId=a.Id
            WHERE a.CompanyId={company} ORDER BY a.MaskedLabel,a.Issuer,a.Id,l.Alias
            """).ToArrayAsync(ct);
        CustomerLedgerOption[] banks=[];
        if(admin)
        {
            var active=await db.Set<CompanyBankAccount>().Where(x=>x.CompanyId==company && x.IsActive)
                .OrderBy(x=>x.BankName).ThenBy(x=>x.Id).Select(x=>new {x.Id,x.BankName,x.AccountNumber}).ToArrayAsync(ct);
            banks=active.Select(x=>new CustomerLedgerOption(x.Id,x.BankName+" · "+RefundAdjustmentIdentity.Mask(x.AccountNumber))).ToArray();
        }
        return new(CompanyOutcome.Success,OutgoingAccounts:new(accounts,banks));
    }

    internal async Task<CustomerLedgerResult> ConfigureAsync(CustomerLedgerRequest request,CancellationToken ct)
    {
        if(request.Action==CustomerLedgerAction.AddOutgoingRefundAccountAlias)
        {
            if(request.OutgoingAlias is not {} alias || !Valid(alias.Alias,120) ||
                !await db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM OutgoingRefundAccounts WHERE CompanyId={company} AND Id={alias.AccountId}").AnyAsync(ct))
                return Invalid("Choose a canonical account and supply its alias.");
            if(await AliasExistsAsync(alias.Alias,ct))
                return new(CompanyOutcome.Conflict,"That alias already belongs to a canonical account in this company.");
            await AddAliasAsync(alias.AccountId,alias.Alias,ct);
            Audit(alias.AccountId,"OutgoingRefundAccountAliasAdded");
        }
        else
        {
            if(request.OutgoingAccount is not {} account || !Valid(account.Issuer,80) || !Valid(account.AccountToken,120) ||
                !Valid(account.Alias,120) || !Valid(account.MaskedLabel,80) ||
                account.Issuer.Any(ch=>!(char.IsAsciiLetterUpper(ch)||char.IsAsciiDigit(ch)||ch=='-')) ||
                account.MaskedLabel.Count(char.IsAsciiDigit)>4 ||
                account.CompanyBankAccountId is Guid bankId && !await db.Set<CompanyBankAccount>().AnyAsync(
                    x=>x.CompanyId==company && x.Id==bankId && x.IsActive,ct))
                return Invalid("Enter a stable issuer code, canonical account token, masked label and valid company bank account link.");
            if(await AliasExistsAsync(account.Alias,ct))
                return new(CompanyOutcome.Conflict,"That alias already belongs to a canonical account in this company.");
            var id=Guid.NewGuid();
            var token=account.CompanyBankAccountId is Guid bank
                ?await BankTokenAsync(bank,ct):CustomerAllocationStore.Fingerprint(new[]{"provider",account.AccountToken});
            if(token is null) return Invalid("Choose an active bank account with a stable account number.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO OutgoingRefundAccounts(Id,CompanyId,Issuer,AccountToken,MaskedLabel,IssuerWide,CompanyBankAccountId)
                VALUES({id},{company},{account.Issuer},{token},{account.MaskedLabel},{account.IssuerWide},{account.CompanyBankAccountId})
                """,ct);
            await AddAliasAsync(id,account.Alias,ct);
            Audit(id,"OutgoingRefundAccountEnrolled");
        }
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Outgoing refund account configuration saved.");
    }

    internal async Task<Identity?> ResolveAsync(string mode,OutgoingRefundIdentityInput? input,string cheque,CancellationToken ct)
    {
        if(input is null || !Valid(input.AccountAlias,120) || !Valid(input.EvidenceReference,120) ||
            input.OriginalPaymentReference.Length!=0 && !Valid(input.OriginalPaymentReference,120))
            return null;
        var alias=Alias(input.AccountAlias);
        var account=await db.Database.SqlQuery<Account>($"""
            SELECT a.Id,a.Issuer,a.AccountToken,a.MaskedLabel,a.IssuerWide,a.CompanyBankAccountId
            FROM OutgoingRefundAliases l JOIN OutgoingRefundAccounts a ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
            WHERE l.CompanyId={company} AND l.Alias={alias}
            """).SingleOrDefaultAsync(ct);
        if(account is null) return null;
        if(account.CompanyBankAccountId is Guid id)
        {
            if(account.AccountToken!=await BankTokenAsync(id,ct)) return null;
        }
        else if(mode is "Bank Transfer" or "Cheque") return null;
        var value=mode=="Cheque"?cheque:input.TransactionId;
        if(!Valid(value,120) || (mode=="Cheque" ? value.Any(ch=>!char.IsAsciiDigit(ch)) :
            value.Contains('@') || value.Any(char.IsWhiteSpace) ||
            mode=="Card Refund" && string.IsNullOrEmpty(input.OriginalPaymentReference) ||
            value==input.OriginalPaymentReference))
            return null;
        var scope=mode=="Cheque"?$"cheque/v1/{account.Id.ToString().ToUpperInvariant()}":
            account.IssuerWide?$"issuer/v1/{account.Issuer}":$"account/v1/{account.Id.ToString().ToUpperInvariant()}";
        return new(account,scope,value,input.EvidenceReference,input.OriginalPaymentReference);
    }

    internal Task<bool> ClaimedInNamespaceAsync(Identity identity,CancellationToken ct)=>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM OutgoingRefundClaims
            WHERE CompanyId={company} AND ExternalIdentity={identity.Value} AND IdentityNamespace={identity.Namespace}
            """).AnyAsync(ct);

    internal Task<bool> ClaimedAsync(Identity identity,CancellationToken ct)=>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM OutgoingRefundClaims
            WHERE CompanyId={company} AND ExternalIdentity={identity.Value} AND (IdentityNamespace={identity.Namespace} OR (IdentityNamespace NOT LIKE 'cheque/%' AND {identity.Namespace} NOT LIKE 'cheque/%'))
            """).AnyAsync(ct);

    internal async Task<OutgoingRefundMatch[]> MatchesAsync(RefundPaymentInput input,Identity identity,
        IReadOnlyList<RefundPaymentInput> inputs,CancellationToken ct)
    {
        var rows=await db.Set<RefundPaymentLine>().Where(x=>x.CompanyId==company && x.Mode!="Cash")
            .Select(x=>new {x.Id,x.Reference,x.Account,x.Mode,x.ChequeNumber,x.ExternalIdentity,x.OutgoingAccountId,
                x.IdentityNamespace,x.EvidenceReference,x.OriginalPaymentReference,x.AmountMinor,x.EffectiveDate}).ToArrayAsync(ct);
        var reference=Legacy(input.Reference);
        var value=Legacy(identity.Value);
        var original=Legacy(identity.Original);
        var matches=new List<OutgoingRefundMatch>();
        foreach(var row in rows)
        {
            var oldReference=Legacy(row.Reference);
            var categories=new List<string>();
            if(input.Mode=="Cheque")
            {
                if(row.Mode=="Cheque" && row.ExternalIdentity is null && value==Legacy(row.ChequeNumber))
                    categories.Add("UnresolvedHistoricalCheque");
            }
            else if(row.Mode!="Cheque")
            {
                if(reference.Length>0 && reference==oldReference) categories.Add("PostedDescriptiveReference");
                if(row.ExternalIdentity is null && value==oldReference) categories.Add("LegacyTransactionReference");
                if(row.ExternalIdentity is null && original.Length>0 && original==oldReference) categories.Add("LegacyOriginalReference");
                if(row.ExternalIdentity==identity.Value) categories.Add("PostedTransactionIdentity");
            }
            if(categories.Count==0) continue;
            var links=await db.Database.SqlQuery<MatchClaim>($"""
                SELECT IdentityNamespace,ExternalIdentity,AccountId,Provenance,EvidenceReference,IsPrimary
                FROM OutgoingRefundClaims WHERE CompanyId={company} AND PaymentId={row.Id}
                """).ToArrayAsync(ct);
            var digest=CustomerAllocationStore.Fingerprint(new {row, Classification=row.ExternalIdentity is null?
                "LegacyUnknown":"OperatorAttested", Claims=links.OrderBy(x=>x.IdentityNamespace,StringComparer.Ordinal)
                    .ThenBy(x=>x.ExternalIdentity,StringComparer.Ordinal).ToArray()});
            var recorded=links.SingleOrDefault(link=>link.IsPrimary) ??
                (links.Length==1?links[0]:null);
            var accountId=recorded?.AccountId??row.OutgoingAccountId;
            var account=accountId is Guid id?await db.Database.SqlQuery<string>(
                $"SELECT MaskedLabel AS Value FROM OutgoingRefundAccounts WHERE CompanyId={company} AND Id={id}").SingleOrDefaultAsync(ct):null;
            matches.AddRange(categories.Select(category=>new OutgoingRefundMatch(row.Id,category,digest,
                Context(category,row.Mode,accountId,account,recorded?.ExternalIdentity??row.ExternalIdentity,
                    recorded?.IdentityNamespace??row.IdentityNamespace,row.Reference,row.OriginalPaymentReference,
                    recorded?.Provenance??"LegacyUnknown",recorded?.EvidenceReference??row.EvidenceReference,
                    links.Length==0?"No recorded claim":links.Any(link=>!link.IsPrimary)?"Evidence link recorded":"Primary claim recorded",
                    input,identity))));
        }
        if(input.Mode!="Cheque" && input.Reference.Trim().Length>0)
        {
            foreach(var other in inputs.Where(other=>other.Id!=input.Id && other.Mode!="Cash" &&
                string.Equals(other.Reference.Trim(),input.Reference.Trim(),StringComparison.OrdinalIgnoreCase)))
            {
                var resolved=await ResolveAsync(other.Mode,other.Identity,other.ChequeNumber,ct);
                matches.Add(new(other.Id,"PreparationDescriptiveReference",
                    CustomerAllocationStore.Fingerprint(new {other,AccountId=resolved?.Account.Id,resolved?.Namespace,resolved?.Value}),
                    Context("PreparationDescriptiveReference",other.Mode,resolved?.Account.Id,resolved?.Account.MaskedLabel,
                        resolved?.Value,resolved?.Namespace,other.Reference,other.Identity?.OriginalPaymentReference,
                        resolved is null?"Unknown":"OperatorAttested",other.Identity?.EvidenceReference,
                        "Saved preparation only",input,identity)));
            }
        }
        return matches.OrderBy(x=>x.PaymentLineId).ThenBy(x=>x.Category,StringComparer.Ordinal).ToArray();
    }

    private static OutgoingRefundMatchContext Context(string category,string mode,Guid? accountId,string? account,
        string? external,string? scope,string? reference,string? original,string provenance,string? evidence,
        string linkStatus,RefundPaymentInput input,Identity identity)
    {
        var explanation=category switch
        {
            "UnresolvedHistoricalCheque"=>"The cheque number matches a historical record with an unresolved issuing account.",
            "LegacyTransactionReference"=>"The outgoing identifier matches a historical reference whose role was never recorded.",
            "LegacyOriginalReference"=>"The original payment reference matches a historical reference whose role was never recorded.",
            "PostedDescriptiveReference"=>"The same descriptive reference appears on a posted payment.",
            "PreparationDescriptiveReference"=>"The same descriptive reference appears on another line in this preparation.",
            _=>"A posted record contains the same recorded transaction token."
        };
        static string Mask(string? value,string fallback)=>string.IsNullOrWhiteSpace(value)?fallback:
            value.Length<=4?"••••":"••••"+value[^4..];
        static string CompareReference(string? a,string? b)=>string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b)?
            "Unavailable":Legacy(a)==Legacy(b)?"Same normalized reference":"Different recorded reference";
        return new(explanation,mode,Mask(account,"Unknown"),Mask(external,"Unavailable"),scope switch
        {
            null=>"Unknown",
            _ when scope.StartsWith("issuer/v1/",StringComparison.Ordinal)=>scope,
            _ when scope.StartsWith("cheque/v1/",StringComparison.Ordinal)=>"Issuing account",
            _=>"Canonical account"
        },Mask(reference,"Unavailable"),Mask(original,mode=="Cheque"?"Not applicable":"Unavailable"),
            accountId is null?"Unknown":accountId==identity.Account.Id?"Same canonical account":"Different canonical accounts",
            external is null?"Unavailable":external==identity.Value?
                scope==identity.Namespace?"Same recorded external identity":"Same recorded token across namespaces":
                "Distinct recorded identifiers; distinct disbursements unconfirmed",
            CompareReference(reference,input.Reference),mode=="Cheque"?"Not applicable":CompareReference(original,identity.Original),
            provenance,string.IsNullOrWhiteSpace(evidence)?"Unavailable":"Restricted: unverified operator reference",
            external is null?"Unavailable":"Recorded",linkStatus);
    }

    internal sealed class MatchClaim
    {
        public string IdentityNamespace { get; set; }="";
        public string ExternalIdentity { get; set; }="";
        public Guid AccountId { get; set; }
        public string Provenance { get; set; }="";
        public string EvidenceReference { get; set; }="";
        public bool IsPrimary { get; set; }
    }

    internal static string ReviewKey(CustomerRefundDraft draft,RefundPaymentPreparation prep,RefundPaymentInput input,
        Identity identity,IReadOnlyList<RefundPaymentInput> inputs,IReadOnlyList<OutgoingRefundMatch> matches)=>
        "v3:"+CustomerAllocationStore.Fingerprint(new {draft.CompanyId,draft.Id,RequestVersion=draft.Version,
            PreparationId=prep.DraftId,PreparationVersion=prep.Version,prep.ActorId,input,AccountId=identity.Account.Id,
            identity.Namespace,identity.Value,inputs,matches});

    internal async Task<OutgoingRefundReviewAssessment> AssessmentAsync(Guid draft,Guid line,Guid submitter,string key,
        OutgoingRefundMatch[] matches,CancellationToken ct)
    {
        var exact=await db.Database.SqlQuery<string>($"""
            SELECT MatchSnapshot AS Value FROM OutgoingRefundReviews WHERE CompanyId={company} AND ReviewKey={key}
                AND ReviewDraftId={draft} AND ReviewLineId={line} AND ActorId<>{submitter} AND MatchSnapshot IS NOT NULL
            """).SingleOrDefaultAsync(ct);
        var prior=exact??await db.Database.SqlQuery<string>($"""
            SELECT MatchSnapshot AS Value FROM OutgoingRefundReviews WHERE CompanyId={company} AND ReviewDraftId={draft}
                AND ReviewLineId={line} AND MatchSnapshot IS NOT NULL ORDER BY RecordedUtc DESC,ReviewKey DESC LIMIT 1
            """).FirstOrDefaultAsync(ct);
        var reviewed=prior is null?null:System.Text.Json.JsonSerializer.Deserialize<OutgoingRefundMatch[]>(prior);
        var changes=CompareMatches(matches,reviewed);
        if(matches.Length==0) return new("NotRequired",key,matches,reviewed,"No current match requires review.",Changes:changes);
        return new(prior is null?"Required":"Stale",key,matches,reviewed,
            "Posting is blocked. The recorded evidence reference cannot establish distinct disbursements; a controlled evidence source is required.",
            EvidenceStatus:"Insufficient",Changes:changes);
    }

    private static OutgoingRefundMatchChange[] CompareMatches(OutgoingRefundMatch[] current,OutgoingRefundMatch[]? reviewed)
    {
        var before=(reviewed??[]).ToDictionary(m=>(m.PaymentLineId,m.Category));
        var after=current.ToDictionary(m=>(m.PaymentLineId,m.Category));
        return before.Keys.Union(after.Keys).OrderBy(k=>k.PaymentLineId).ThenBy(k=>k.Category,StringComparer.Ordinal)
            .Select(key=>
            {
                before.TryGetValue(key,out var old);
                after.TryGetValue(key,out var next);
                if(old is null) return new OutgoingRefundMatchChange(key.PaymentLineId,key.Category,"New",[]);
                if(next is null) return new OutgoingRefundMatchChange(key.PaymentLineId,key.Category,"Removed",[]);
                if(old==next) return new OutgoingRefundMatchChange(key.PaymentLineId,key.Category,"Unchanged",[]);
                if(old.Context is not {} a || next.Context is not {} b)
                    return new OutgoingRefundMatchChange(key.PaymentLineId,key.Category,"Changed",["Historical detail unavailable"]);
                var fields=new List<string>();
                if(a.AccountRelationship!=b.AccountRelationship || a.MaskedAccount!=b.MaskedAccount)
                    fields.Add("Canonical account");
                if(a.IdentityRelationship!=b.IdentityRelationship || a.MaskedIdentity!=b.MaskedIdentity || a.NamespaceKind!=b.NamespaceKind)
                    fields.Add("External identity");
                if(a.Provenance!=b.Provenance || a.IdentityAvailability!=b.IdentityAvailability)
                    fields.Add("Identity classification");
                if(a.LinkStatus!=b.LinkStatus || a.EvidenceAvailability!=b.EvidenceAvailability)
                    fields.Add("Evidence and identity links");
                if(a.MaskedReference!=b.MaskedReference || a.MaskedOriginalReference!=b.MaskedOriginalReference ||
                    a.DescriptiveRelationship!=b.DescriptiveRelationship || a.OriginalRelationship!=b.OriginalRelationship)
                    fields.Add("References");
                if(fields.Count==0) fields.Add("Protected matching attributes changed");
                return new OutgoingRefundMatchChange(key.PaymentLineId,key.Category,"Changed",fields);
            }).ToArray();
    }

    internal async Task<CustomerLedgerResult> ReviewAsync(Guid draft,string key,Guid submitter,Guid paymentId,
        OutgoingRefundMatch[] matches,string reason,CancellationToken ct)
    {
        if(actor==submitter || !Valid(reason,500))
            return Invalid("An independent authorized reviewer and a decision reason are required.");
        var assessment=await AssessmentAsync(draft,paymentId,submitter,key,matches,ct);
        if(assessment.EvidenceStatus=="Insufficient")
            return Invalid(assessment.Message);
        var snapshot=System.Text.Json.JsonSerializer.Serialize(matches);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO OutgoingRefundReviews(CompanyId,ReviewKey,ActorId,Reason,RecordedUtc,ReviewDraftId,ReviewLineId,MatchSnapshot)
            VALUES({company},{key},{actor},{reason},{DateTime.UtcNow},{draft},{paymentId},{snapshot})
            """,ct);
        Audit(paymentId,"OutgoingRefundIdentityReviewed");
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Outgoing payment identity review recorded.");
    }

    internal async Task<CustomerLedgerResult> LinkAsync(CustomerLedgerRequest request,Guid year,CancellationToken ct)
    {
        if(request.OutgoingDecision is not {AlternateIdentity: {} alternate} decision || !Valid(decision.Reason,500))
            return Invalid("Choose a posted payment, supporting evidence and a decision reason.");
        var row=await (from line in db.Set<RefundPaymentLine>()
            join posted in db.Set<CustomerPostedRefund>() on line.DraftId equals posted.DraftId
            join draft in db.Set<CustomerRefundDraft>() on line.DraftId equals draft.Id
            where line.Id==decision.PaymentId && line.CompanyId==company && draft.CompanyId==company &&
                draft.FinancialYearId==year && posted.CompanyId==company &&
                (request.CustomerId==null || draft.CustomerId==request.CustomerId)
            select new {line,posted.ActorId}).SingleOrDefaultAsync(ct);
        if(row is null || row.ActorId==actor || row.line.Mode=="Cash" ||
            row.line.Mode=="Cheque" && row.line.OutgoingAccountId is not null)
            return Invalid("An independent reviewer must link evidence to an eligible posted payment.");
        var identity=await ResolveAsync(row.line.Mode,alternate,row.line.ChequeNumber,ct);
        if(identity is null || await ClaimedAsync(identity,ct))
            return Invalid("Enter distinct, supported identity evidence. A claimed identity cannot be linked again.");
        if(row.line.Mode=="Cheque")
        {
            var aliases=await db.Database.SqlQuery<string>($"SELECT Alias AS Value FROM OutgoingRefundAliases WHERE CompanyId={company} AND AccountId={identity.Account.Id}").ToArrayAsync(ct);
            if(!aliases.Any(a=>Legacy(a)==Legacy(row.line.Account)))
                return Invalid("Map the historical cheque account alias before linking its instrument.");
        }
        var key=CustomerAllocationStore.Fingerprint(new {row.line.Id,identity.Namespace,identity.Value,identity.Evidence});
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO OutgoingRefundReviews(CompanyId,ReviewKey,ActorId,Reason,RecordedUtc,PaymentId,AccountId,IdentityNamespace,ExternalIdentity,EvidenceReference)
            VALUES({company},{key},{actor},{decision.Reason},{DateTime.UtcNow},{row.line.Id},{identity.Account.Id},
                {identity.Namespace},{identity.Value},{identity.Evidence})
            """,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO OutgoingRefundClaims(CompanyId,IdentityNamespace,ExternalIdentity,PaymentId,AccountId,Provenance,EvidenceReference,IsPrimary)
            VALUES({company},{identity.Namespace},{identity.Value},{row.line.Id},{identity.Account.Id},'OperatorAttested',{identity.Evidence},0)
            """,ct);
        Audit(row.line.Id,"OutgoingRefundIdentityLinked");
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Outgoing payment identity evidence linked.");
    }

    private async Task<string?> BankTokenAsync(Guid id,CancellationToken ct)
    {
        var number=await db.Set<CompanyBankAccount>().Where(x=>x.CompanyId==company && x.Id==id && x.IsActive)
            .Select(x=>x.AccountNumber).SingleOrDefaultAsync(ct);
        if(string.IsNullOrWhiteSpace(number)) return null;
        return CustomerAllocationStore.Fingerprint(new[]{"bank",string.Concat(number.Where(ch=>!char.IsWhiteSpace(ch)))});
    }

    private Task<bool> AliasExistsAsync(string alias,CancellationToken ct)
    {
        var key=Alias(alias);
        return db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM OutgoingRefundAliases WHERE CompanyId={company} AND Alias={key}").AnyAsync(ct);
    }

    private Task AddAliasAsync(Guid account,string alias,CancellationToken ct)
    {
        var key=Alias(alias);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO OutgoingRefundAliases(CompanyId,Alias,AccountId) VALUES({company},{key},{account})
            """,ct);
    }

    private void Audit(Guid id,string action)=>db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,
        ActorKind="User",Action=action,RecordType="OutgoingRefundIdentity",RecordId=id.ToString(),ChangesJson="{}"});

    private static bool Valid(string value,int limit)=>value.Length>0 && value.Length<=limit &&
        value==value.Trim() && !value.Any(char.IsControl);
    private static string Alias(string value)=>value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    private static string Legacy(string value)=>string.Concat(Alias(value).Where(char.IsLetterOrDigit));
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
