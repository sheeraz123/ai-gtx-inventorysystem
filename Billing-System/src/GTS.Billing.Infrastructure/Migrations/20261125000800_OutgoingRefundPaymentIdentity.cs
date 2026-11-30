using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000800_OutgoingRefundPaymentIdentity")]
public sealed class OutgoingRefundPaymentIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        INSERT INTO Modules(Code,Name) VALUES ('outgoing-refund-identity','Outgoing refund identity');
        ALTER TABLE RefundPaymentPreparations ADD COLUMN PostingOperationId TEXT;
        ALTER TABLE RefundPaymentPreparations ADD COLUMN PostingRequestVersion INTEGER;
        ALTER TABLE RefundPaymentLines ADD COLUMN OutgoingAccountId TEXT;
        ALTER TABLE RefundPaymentLines ADD COLUMN IdentityNamespace TEXT;
        ALTER TABLE RefundPaymentLines ADD COLUMN ExternalIdentity TEXT;
        ALTER TABLE RefundPaymentLines ADD COLUMN EvidenceReference TEXT;
        ALTER TABLE RefundPaymentLines ADD COLUMN OriginalPaymentReference TEXT;

        CREATE TABLE OutgoingRefundAccounts(
            Id TEXT PRIMARY KEY NOT NULL, CompanyId TEXT NOT NULL REFERENCES Companies(Id),
            Issuer TEXT NOT NULL COLLATE BINARY, AccountToken TEXT NOT NULL COLLATE BINARY,
            MaskedLabel TEXT NOT NULL, IssuerWide INTEGER NOT NULL CHECK(IssuerWide IN (0,1)),
            CompanyBankAccountId TEXT REFERENCES CompanyBankAccounts(Id),
            UNIQUE(CompanyId,Id), UNIQUE(CompanyId,AccountToken), UNIQUE(CompanyId,CompanyBankAccountId)
        );
        CREATE TABLE OutgoingRefundAliases(
            CompanyId TEXT NOT NULL, Alias TEXT NOT NULL COLLATE BINARY, AccountId TEXT NOT NULL,
            PRIMARY KEY(CompanyId,Alias),
            FOREIGN KEY(CompanyId,AccountId) REFERENCES OutgoingRefundAccounts(CompanyId,Id)
        );
        CREATE TABLE OutgoingRefundClaims(
            CompanyId TEXT NOT NULL, IdentityNamespace TEXT NOT NULL COLLATE BINARY,
            ExternalIdentity TEXT NOT NULL COLLATE BINARY, PaymentId TEXT NOT NULL REFERENCES RefundPaymentLines(Id),
            AccountId TEXT NOT NULL, Provenance TEXT NOT NULL CHECK(Provenance IN ('OperatorAttested','IndependentlyVerified')),
            EvidenceReference TEXT NOT NULL CHECK(length(trim(EvidenceReference)) BETWEEN 1 AND 120),
            IsPrimary INTEGER NOT NULL CHECK(IsPrimary IN (0,1)),
            PRIMARY KEY(CompanyId,IdentityNamespace,ExternalIdentity),
            FOREIGN KEY(CompanyId,AccountId) REFERENCES OutgoingRefundAccounts(CompanyId,Id)
        );
        CREATE UNIQUE INDEX UX_OutgoingRefundClaims_Primary ON OutgoingRefundClaims(PaymentId) WHERE IsPrimary=1;
        CREATE UNIQUE INDEX UX_OutgoingRefundClaims_ElectronicValue
        ON OutgoingRefundClaims(CompanyId,ExternalIdentity) WHERE substr(IdentityNamespace,1,7)<>'cheque/';
        CREATE TABLE OutgoingRefundReviews(
            CompanyId TEXT NOT NULL REFERENCES Companies(Id), ReviewKey TEXT NOT NULL, ActorId TEXT NOT NULL REFERENCES Users(Id),
            Reason TEXT NOT NULL CHECK(length(trim(Reason)) BETWEEN 1 AND 500), RecordedUtc TEXT NOT NULL,
            ReviewDraftId TEXT REFERENCES CustomerRefundDrafts(Id), ReviewLineId TEXT, MatchSnapshot TEXT,
            PaymentId TEXT REFERENCES RefundPaymentLines(Id), AccountId TEXT,
            IdentityNamespace TEXT, ExternalIdentity TEXT, EvidenceReference TEXT,
            CHECK((ReviewDraftId IS NULL AND ReviewLineId IS NULL AND MatchSnapshot IS NULL) OR
                (ReviewDraftId IS NOT NULL AND ReviewLineId IS NOT NULL AND MatchSnapshot IS NOT NULL AND
                 substr(ReviewKey,1,3) IN ('v2:','v3:') AND length(ReviewKey)=67 AND PaymentId IS NULL)),
            PRIMARY KEY(CompanyId,ReviewKey),
            FOREIGN KEY(CompanyId,AccountId) REFERENCES OutgoingRefundAccounts(CompanyId,Id)
        );
        CREATE TRIGGER OutgoingRefundAccounts_Validate BEFORE INSERT ON OutgoingRefundAccounts
        WHEN EXISTS(SELECT 1 FROM OutgoingRefundAccounts a WHERE a.Id=NEW.Id OR (a.CompanyId=NEW.CompanyId AND
            (a.AccountToken=NEW.AccountToken OR (a.Issuer=NEW.Issuer AND a.IssuerWide<>NEW.IssuerWide)
             OR a.CompanyBankAccountId=NEW.CompanyBankAccountId)))
          OR (NEW.CompanyBankAccountId IS NOT NULL AND NOT EXISTS(
              SELECT 1 FROM CompanyBankAccounts b WHERE b.Id=NEW.CompanyBankAccountId AND b.CompanyId=NEW.CompanyId AND b.IsActive=1))
        BEGIN SELECT RAISE(ABORT,'Conflicting outgoing refund account'); END;
        CREATE TRIGGER OutgoingRefundAliases_Validate BEFORE INSERT ON OutgoingRefundAliases
        WHEN NOT EXISTS(SELECT 1 FROM OutgoingRefundAccounts a WHERE a.Id=NEW.AccountId AND a.CompanyId=NEW.CompanyId)
          OR EXISTS(SELECT 1 FROM OutgoingRefundAliases a WHERE a.CompanyId=NEW.CompanyId AND a.Alias=NEW.Alias)
        BEGIN SELECT RAISE(ABORT,'Conflicting outgoing refund alias'); END;
        CREATE TRIGGER OutgoingRefundReviews_Validate BEFORE INSERT ON OutgoingRefundReviews
        WHEN NEW.ReviewDraftId IS NOT NULL AND NOT EXISTS(
            SELECT 1 FROM CustomerRefundDrafts d JOIN RefundPaymentPreparations p ON p.DraftId=d.Id
            WHERE d.Id=NEW.ReviewDraftId AND d.CompanyId=NEW.CompanyId AND p.ActorId<>NEW.ActorId)
        BEGIN SELECT RAISE(ABORT,'Outgoing refund review requires an independent company-scoped preparation'); END;
        CREATE TRIGGER OutgoingRefundReviews_NoReplace BEFORE INSERT ON OutgoingRefundReviews
        WHEN EXISTS(SELECT 1 FROM OutgoingRefundReviews r WHERE r.CompanyId=NEW.CompanyId AND r.ReviewKey=NEW.ReviewKey)
        BEGIN SELECT RAISE(ABORT,'Outgoing refund review is immutable'); END;
        CREATE TRIGGER OutgoingRefundClaims_Validate BEFORE INSERT ON OutgoingRefundClaims
        WHEN EXISTS(SELECT 1 FROM OutgoingRefundClaims c WHERE
             (c.CompanyId=NEW.CompanyId AND c.ExternalIdentity=NEW.ExternalIdentity AND
                (c.IdentityNamespace=NEW.IdentityNamespace OR
                    (substr(c.IdentityNamespace,1,7)<>'cheque/' AND substr(NEW.IdentityNamespace,1,7)<>'cheque/'))) 
             OR (c.PaymentId=NEW.PaymentId AND c.IsPrimary=1 AND NEW.IsPrimary=1))
          OR NOT EXISTS(SELECT 1 FROM RefundPaymentLines l JOIN OutgoingRefundAccounts a ON a.CompanyId=l.CompanyId
              AND a.Id=NEW.AccountId WHERE l.Id=NEW.PaymentId AND l.CompanyId=NEW.CompanyId AND l.Mode<>'Cash'
              AND (l.Mode NOT IN ('Cheque','Bank Transfer') OR EXISTS(SELECT 1 FROM CompanyBankAccounts b
                  WHERE b.Id=a.CompanyBankAccountId AND b.CompanyId=a.CompanyId AND b.IsActive=1))
              AND NEW.IdentityNamespace=CASE WHEN l.Mode='Cheque' THEN 'cheque/v1/'||upper(a.Id)
                  WHEN a.IssuerWide=1 THEN 'issuer/v1/'||a.Issuer ELSE 'account/v1/'||upper(a.Id) END
              AND ((NEW.IsPrimary=1 AND l.OutgoingAccountId=NEW.AccountId AND l.IdentityNamespace=NEW.IdentityNamespace
                    AND l.ExternalIdentity=NEW.ExternalIdentity AND l.EvidenceReference=NEW.EvidenceReference
                    AND NEW.Provenance='OperatorAttested')
                   OR (NEW.IsPrimary=0 AND NEW.Provenance='OperatorAttested' AND
                       (l.Mode<>'Cheque' OR (l.OutgoingAccountId IS NULL AND NEW.ExternalIdentity=l.ChequeNumber))
                       AND EXISTS(SELECT 1 FROM OutgoingRefundReviews r JOIN CustomerPostedRefunds p
                           ON p.CompanyId=l.CompanyId AND p.DraftId=l.DraftId
                           WHERE r.CompanyId=l.CompanyId AND r.PaymentId=l.Id AND r.AccountId=NEW.AccountId
                             AND r.IdentityNamespace=NEW.IdentityNamespace AND r.ExternalIdentity=NEW.ExternalIdentity
                             AND r.EvidenceReference=NEW.EvidenceReference AND r.ActorId<>p.ActorId))))
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity is already claimed or invalid'); END;
        CREATE TRIGGER OutgoingRefundPosted_RequireOperation BEFORE INSERT ON CustomerPostedRefunds
        WHEN NOT EXISTS(SELECT 1 FROM RefundPaymentPreparations p WHERE p.DraftId=NEW.DraftId
            AND p.Version=NEW.PreparationVersion AND p.PostingOperationId=NEW.OperationId
            AND p.PostingRequestVersion=NEW.RequestVersion)
        BEGIN SELECT RAISE(ABORT,'Refund posting requires an exact saved operation'); END;
        CREATE TRIGGER OutgoingRefundLine_RequireIdentity BEFORE INSERT ON RefundPaymentLines
        WHEN (NEW.Mode<>'Cash' AND (NEW.OutgoingAccountId IS NULL OR length(coalesce(NEW.IdentityNamespace,''))=0
                OR length(coalesce(NEW.ExternalIdentity,'')) NOT BETWEEN 1 AND 120
                OR length(trim(coalesce(NEW.EvidenceReference,''))) NOT BETWEEN 1 AND 120
                OR NEW.Mode='Card Refund' AND (length(coalesce(NEW.OriginalPaymentReference,''))=0
                    OR NEW.OriginalPaymentReference=NEW.ExternalIdentity)
                OR NEW.Mode='Cheque' AND NEW.ChequeNumber<>NEW.ExternalIdentity))
          OR (NEW.Mode='Cash' AND (NEW.OutgoingAccountId IS NOT NULL OR NEW.IdentityNamespace IS NOT NULL
                OR NEW.ExternalIdentity IS NOT NULL OR NEW.EvidenceReference IS NOT NULL OR NEW.OriginalPaymentReference IS NOT NULL))
        BEGIN SELECT RAISE(ABORT,'Outgoing refund payment requires a canonical identity'); END;
        CREATE TRIGGER OutgoingRefundLine_Claim AFTER INSERT ON RefundPaymentLines
        WHEN NEW.Mode<>'Cash'
        BEGIN
            INSERT INTO OutgoingRefundClaims
                (CompanyId,IdentityNamespace,ExternalIdentity,PaymentId,AccountId,Provenance,EvidenceReference,IsPrimary)
            VALUES (NEW.CompanyId,NEW.IdentityNamespace,NEW.ExternalIdentity,NEW.Id,NEW.OutgoingAccountId,
                'OperatorAttested',NEW.EvidenceReference,1);
            SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM OutgoingRefundClaims c WHERE c.PaymentId=NEW.Id AND c.IsPrimary=1)
                THEN RAISE(ABORT,'Outgoing refund payment requires an identity claim') END;
        END;
        CREATE TRIGGER OutgoingRefundAccounts_NoUpdate BEFORE UPDATE ON OutgoingRefundAccounts
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundAccounts_NoDelete BEFORE DELETE ON OutgoingRefundAccounts
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundAliases_NoUpdate BEFORE UPDATE ON OutgoingRefundAliases
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundAliases_NoDelete BEFORE DELETE ON OutgoingRefundAliases
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundClaims_NoUpdate BEFORE UPDATE ON OutgoingRefundClaims
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundClaims_NoDelete BEFORE DELETE ON OutgoingRefundClaims
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundReviews_NoUpdate BEFORE UPDATE ON OutgoingRefundReviews
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        CREATE TRIGGER OutgoingRefundReviews_NoDelete BEFORE DELETE ON OutgoingRefundReviews
        BEGIN SELECT RAISE(ABORT,'Outgoing refund identity records are immutable'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)=>
        throw new NotSupportedException("Outgoing refund identity history cannot be downgraded.");
}
