using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.CustomerImportExecutionService;

namespace GTS.Billing.Infrastructure;

public sealed partial class CustomerImportExecutor(DevelopmentDatabase database) : ICustomerImportExecutor
{
    public async Task<CustomerImportExecutionResult> ExecuteAsync(CustomerImportExecutionCommand command,
        VerifiedCustomerImportSource evidence,AuthenticatedIdentity actor,CancellationToken ct)
    {
        var source=evidence.Source;
        var commitStarted=false;
        try
        {
            if(command.CompanyId!=source.CompanyId || command.OperationId==Guid.Empty ||
                command.Selected.Count is <1 or >100 || command.RuleVersion!=CustomerImportDestinationMatching.Rules ||
                !StringComparer.OrdinalIgnoreCase.Equals(command.SourceFileFingerprint,source.SourceFile.Sha256) ||
                !StringComparer.OrdinalIgnoreCase.Equals(command.SourceFileFingerprint,source.Source.SourceFileFingerprint))
                throw Stop(CustomerImportExecutionStatus.InvalidInput,"InvalidCommand");
            var system=command.SourceSystem.Trim().ToUpperInvariant();
            var selected=command.Selected.ToHashSet();
            var skipped=command.Skipped.ToHashSet();
            var invalid=command.SkippedInvalidRows.ToHashSet();
            var reviews=command.ReviewedSameYearChanges.ToDictionary(r=>r.Identity);
            var scope=source.Source.Candidates.Select(r=>r.Identity).ToHashSet();
            if(selected.Count!=command.Selected.Count || skipped.Count!=command.Skipped.Count ||
                invalid.Count!=command.SkippedInvalidRows.Count || selected.Overlaps(skipped) ||
                !scope.SetEquals(selected.Concat(skipped)) || scope.Any(id=>id.SourceSystem!=system) ||
                !invalid.SetEquals(source.Source.InvalidIdentityRows.Select(r=>new LegacySourceRowRef(r.Worksheet,r.Row,r.FinancialYear))) ||
                reviews.Keys.Any(id=>!selected.Contains(id)) || reviews.Values.Any(r=>r.ReasonCode is not ("CorrectedSourceRecord" or "ConfirmedSameYearRevision")))
                throw Stop(CustomerImportExecutionStatus.InvalidInput,"IncompleteSelectionOrInvalidReview");
            var mappingFingerprint=Hash(command.HeaderMapping?.OrderBy(x=>x.Key).ToArray()??[]);
            var requestFingerprint=Hash(new
            {
                command.CompanyId,command.OperationId,Actor=actor.UserId,SourceSystem=system,File=source.SourceFile.Sha256,
                command.Worksheet,mappingFingerprint,command.ApprovedPreviewFingerprint,command.RuleVersion,
                Selected=Order(selected),Skipped=Order(skipped),Invalid=invalid.OrderBy(r=>r.Worksheet,StringComparer.Ordinal).ThenBy(r=>r.Row),
                SourceDecisions=command.SourceDecisions.OrderBy(d=>d.ConflictId,StringComparer.Ordinal),
                DestinationDecisions=command.DestinationDecisions.OrderBy(d=>d.ConflictId,StringComparer.Ordinal).ThenBy(d=>d.Kind),
                Reviews=reviews.Values.OrderBy(r=>r.Identity.CompanyCode,StringComparer.Ordinal).ThenBy(r=>r.Identity.CustomerCode,StringComparer.Ordinal)
            });
            await using var db=database.OpenExisting();
            await db.Database.OpenConnectionAsync(ct);
            await using var transaction=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:false);
            await using var enlisted=await db.Database.UseTransactionAsync(transaction,ct);
            var installation=database.ExpectedInstallationId();
            var authorization=await Authorize(db,installation,command.CompanyId,actor,ct);
            if((command.HeaderMapping is {Count:>0} || command.SourceDecisions.Count>0 ||
                command.DestinationDecisions.Count>0 || reviews.Count>0) && !authorization.Resolve)
                throw Stop(CustomerImportExecutionStatus.Forbidden,"ImportResolutionPermissionRequired");
            var prior=await db.Set<CustomerImportBatch>().AsNoTracking().SingleOrDefaultAsync(
                b=>b.CompanyId==command.CompanyId && b.OperationId==command.OperationId,ct);
            if(prior is not null)
                return await ReadCommittedReceipt(db,prior,actor,authorization,requestFingerprint,ct);

            var keys=scope.Select(id=>new ImportMappingKey(command.CompanyId,id)).ToArray();
            var read=await CustomerImportDestinationReader.ReadInTransactionAsync(db,installation,command.CompanyId,keys,actor,ct);
            if(read.Outcome!=CustomerOutcome.Success || read.Snapshot is not { } snapshot)
                throw Stop(read.Outcome==CustomerOutcome.SessionRequired?CustomerImportExecutionStatus.SessionRequired:
                    read.Outcome==CustomerOutcome.Forbidden?CustomerImportExecutionStatus.Forbidden:
                    read.MappingState==ImportMappingState.SchemaUnavailable?CustomerImportExecutionStatus.SchemaUnavailable:
                    CustomerImportExecutionStatus.Blocked,"DestinationEvidenceUnavailable");
            var preview=CustomerImportDestinationMatching.Build(source,snapshot,ct);
            if(preview.RejectedDecisions.Count!=0 || !StringComparer.OrdinalIgnoreCase.Equals(preview.Fingerprint,command.ApprovedPreviewFingerprint))
                throw Stop(CustomerImportExecutionStatus.StalePreview,"DestinationPreviewChanged");
            var proposals=preview.Rows.Where(r=>selected.Contains(r.Source.Identity)).ToArray();
            if(proposals.Any(r=>r.Action is not (ImportProposalAction.Insert or ImportProposalAction.Update or ImportProposalAction.Unchanged)
                || r.Source.Master is null || r.Source.SelectedYear is null))
                throw Stop(CustomerImportExecutionStatus.Blocked,"SelectedIdentityIneligible");
            if(proposals.Any(r=>r.Action==ImportProposalAction.Insert?!authorization.Insert:!authorization.Update))
                throw Stop(CustomerImportExecutionStatus.Forbidden,"MasterWriteOrAcceptancePermissionRequired");

            var ids=proposals.Select(r=>r.CustomerId).OfType<Guid>().ToArray();
            var customers=await db.Set<Customer>().Where(x=>x.CompanyId==command.CompanyId && ids.Contains(x.Id))
                .ToDictionaryAsync(x=>x.Id,ct);
            var opening=(await db.Set<CustomerOpeningBalanceDraft>().AsNoTracking()
                .Where(x=>x.CompanyId==command.CompanyId && ids.Contains(x.CustomerId)).ToArrayAsync(ct)).ToLookup(x=>x.CustomerId);
            if(ids.Any(id=>!customers.ContainsKey(id) || opening[id].Count()!=1 || !ValidOpening(opening[id].Single())))
                throw Stop(CustomerImportExecutionStatus.Blocked,"ExistingCustomerOpeningDraftInconsistent");
            var addresses=(await db.Set<CustomerAddress>().Where(x=>x.CompanyId==command.CompanyId && ids.Contains(x.CustomerId))
                .ToArrayAsync(ct)).ToLookup(x=>x.CustomerId);
            var contacts=(await db.Set<CustomerContact>().Where(x=>x.CompanyId==command.CompanyId && ids.Contains(x.CustomerId))
                .ToArrayAsync(ct)).ToLookup(x=>x.CustomerId);
            var maps=await db.Set<LegacyCustomerIdentityMap>().Where(x=>x.CompanyId==command.CompanyId && ids.Contains(x.CustomerId))
                .ToDictionaryAsync(x=>x.CustomerId,ct);
            var batch=new CustomerImportBatch
            {
                Id=Guid.NewGuid(),CompanyId=command.CompanyId,ImportType="Customer",SourceSystem=system,
                FileFingerprint=source.SourceFile.Sha256.ToUpperInvariant(),Worksheet=command.Worksheet,
                SourceFileName=SafeFileName(source.SourceFile.FileName),MappingFingerprint=mappingFingerprint,
                PreviewFingerprint=preview.Fingerprint,OperationId=command.OperationId,ActorId=actor.UserId,
                CreatedUtc=DateTime.UtcNow,Status="Pending",RuleVersion=command.RuleVersion,
                SourceRowCount=source.Source.Summary.SourceRows,SourceIdentityCount=scope.Count,InvalidIdentityRowCount=invalid.Count
            };
            db.Add(batch);
            await db.SaveChangesAsync(ct);
            var pending=new List<Acceptance>();
            var counts=new Dictionary<string,int>(StringComparer.Ordinal);
            void CountOutcome(string status)=>counts[status]=counts.GetValueOrDefault(status)+1;
            foreach(var row in proposals)
            {
                ct.ThrowIfCancellationRequested();
                var identity=row.Source.Identity;
                var mapKey=new ImportMappingKey(command.CompanyId,identity);
                var mapped=snapshot.Mappings[mapKey].Mapping;
                LegacyCustomerIdentityMap? existingMap=null;
                if(row.CustomerId is Guid target && maps.TryGetValue(target,out var trackedMap))
                {
                    existingMap=trackedMap;
                    if(mapped is null || mapped.Version!=trackedMap.Version || mapped.CustomerId!=target ||
                        trackedMap.SourceSystem!=identity.SourceSystem || trackedMap.LegacyCompanyCode!=identity.CompanyCode ||
                        trackedMap.LegacyCustomerCode!=identity.CustomerCode)
                        throw Stop(CustomerImportExecutionStatus.Blocked,"DestinationAlreadyMapped");
                }
                var master=row.Source.Master!;
                var normalized=Hash(master);
                var year=row.Source.SelectedYear!.StartYear;
                if(existingMap is not null && year<existingMap.LastAcceptedYear)
                    throw Stop(CustomerImportExecutionStatus.Blocked,"OlderThanAcceptedSource");
                var sameYearChange=existingMap is not null && year==existingMap.LastAcceptedYear &&
                    normalized!=existingMap.LastAcceptedFingerprint;
                var approved=reviews.GetValueOrDefault(identity);
                if(sameYearChange && approved is null || !sameYearChange && approved is not null)
                    throw Stop(CustomerImportExecutionStatus.StalePreview,"SameYearReviewRequiredOrStale");
                var write=ApplyMaster(db,actor,batch,row,customers,addresses,contacts);
                var expected=row.Action switch
                {
                    ImportProposalAction.Insert=>"Inserted",ImportProposalAction.Update=>"Updated",_=>"Unchanged"
                };
                if(write.Outcome!=expected)
                    throw Stop(CustomerImportExecutionStatus.StalePreview,"ActualFieldChangesDiffer");
                var outcome=Outcome(batch,row,write.Customer.Id,write.Outcome,normalized,write.ChangedFields);
                if(approved is not null)
                {
                    outcome.ResolutionCategory="SAME_YEAR_REVIEW";
                    outcome.ResolutionReason=approved.ReasonCode;
                }
                else if(row.AcceptedDecisions.Count>0 || row.Source.AppliedResolutions.Count>0)
                {
                    outcome.ResolutionCategory="REVIEWED";
                    outcome.ResolutionReason="Operator accepted the recorded source or destination review evidence.";
                }
                var audit=Audit(batch,"CustomerImportOutcome",outcome.Id,"CustomerImport"+write.Outcome,
                    new {batch.Id,batch.OperationId,CustomerId=write.Customer.Id,outcome.CandidateFingerprint,
                        outcome.EvidenceFingerprint,write.ChangedFields,outcome.ResolutionCategory,outcome.ResolutionReason});
                outcome.AuditEventId=audit.Id;
                db.Add(audit);db.Add(outcome);
                var fields=FieldBaselines(mapKey,master,write);
                if(existingMap is null || year!=existingMap.LastAcceptedYear || normalized!=existingMap.LastAcceptedFingerprint ||
                    mapped is null || !SameBaselines(mapped.AcceptedFields,fields))
                    pending.Add(new(identity,write.Customer.Id,existingMap,outcome,fields));
                CountOutcome(write.Outcome);
            }

            foreach(var row in preview.Rows.Where(r=>skipped.Contains(r.Source.Identity)))
            {
                ct.ThrowIfCancellationRequested();
                var status=row.Action switch {ImportProposalAction.Invalid=>"Invalid",ImportProposalAction.Blocked=>"Blocked",
                    ImportProposalAction.ReviewRequired=>"Rejected",_=>"Skipped"};
                var outcome=Outcome(batch,row,null,status,Hash(row.Source.Fingerprint),[]);
                outcome.ResolutionCategory=row.Action==ImportProposalAction.Skipped?"SKIPPED_BY_REVIEW":"EXPLICIT_EXCLUSION";
                db.Add(outcome);
                CountOutcome(status);
            }
            foreach(var r in invalid.OrderBy(r=>r.Worksheet,StringComparer.Ordinal).ThenBy(r=>r.Row))
            {
                ct.ThrowIfCancellationRequested();
                var fingerprint=Hash(new {batch.FileFingerprint,r.Worksheet,r.Row});
                db.Add(new CustomerImportOutcome
                {
                    Id=Guid.NewGuid(),CompanyId=batch.CompanyId,BatchId=batch.Id,SourceSystem=system,SourceYear=r.Year?.StartYear,
                    SourceRowsJson=JsonSerializer.Serialize(new[]{new {r.Worksheet,r.Row}}),CandidateFingerprint=fingerprint,
                    NormalizedSourceFingerprint=fingerprint,EvidenceFingerprint=fingerprint,ProposedAction="Invalid",
                    Outcome="Invalid",ChangedFieldsJson="[]",ResolutionCategory="EXPLICIT_EXCLUSION"
                });
                CountOutcome("Invalid");
            }
            // Save ordering is intentional: pending batch and outcomes, terminal batch audit and update, mapping, then baselines.
            await db.SaveChangesAsync(ct);
            foreach(var (status,count) in counts) Count(batch,status,count);
            batch.CompletedUtc=DateTime.UtcNow;
            var mappingWrites=pending.Count;
            var baselineWrites=pending.Sum(p=>p.Fields.Count);
            var completion=Audit(batch,"CustomerImportBatch",batch.Id,"CustomerImportCompleted",
                new {RequestFingerprint=requestFingerprint,batch.OperationId,batch.PreviewFingerprint,batch.FileFingerprint,
                    MappingWrites=mappingWrites,BaselineWrites=baselineWrites,batch.Inserted,batch.Updated,batch.Unchanged,
                    batch.Skipped,batch.Invalid,batch.Blocked,batch.Rejected});
            db.Add(completion);
            batch.AuditEventId=completion.Id;
            batch.Status="Completed";
            await db.SaveChangesAsync(ct);
            var baselines=new List<LegacyCustomerFieldBaseline>();
            foreach(var p in pending)
            {
                var map=p.Existing??new LegacyCustomerIdentityMap {Id=Guid.NewGuid(),CompanyId=batch.CompanyId,
                    CustomerId=p.Customer,SourceSystem=p.Identity.SourceSystem,LegacyCompanyCode=p.Identity.CompanyCode,
                    LegacyCustomerCode=p.Identity.CustomerCode,Status="Accepted"};
                if(p.Existing is null) db.Add(map);
                map.Version=checked(map.Version+1);
                map.LastAcceptedYear=p.Outcome.SourceYear!.Value;
                map.LastAcceptedFingerprint=p.Outcome.NormalizedSourceFingerprint;
                map.BatchId=batch.Id;map.OutcomeId=p.Outcome.Id;map.AcceptedUtc=batch.CompletedUtc.Value;
                foreach(var field in p.Fields)
                    baselines.Add(new LegacyCustomerFieldBaseline {Id=Guid.NewGuid(),CompanyId=batch.CompanyId,MappingId=map.Id,
                        BatchId=batch.Id,OutcomeId=p.Outcome.Id,CustomerId=map.CustomerId,SourceYear=map.LastAcceptedYear,
                        FieldKey=field.FieldKey,RuleVersion=field.RuleVersion,AddressId=field.AddressId,ContactId=field.ContactId,
                        SourceValueFingerprint=field.SourceValueFingerprint,DestinationValueFingerprint=field.DestinationValueFingerprint});
            }
            // EF may order updates after inserts. Save mapping changes separately when adding dependent baseline rows.
            await db.SaveChangesAsync(ct);
            db.AddRange(baselines);
            await db.SaveChangesAsync(ct);
            ct.ThrowIfCancellationRequested();
            commitStarted=true;
            await transaction.CommitAsync(CancellationToken.None);
            return new(CustomerImportExecutionStatus.Completed,Receipt(batch,mappingWrites,baselineWrites));
        }
        catch(Stopped e){return new(e.Status,Code:e.Code);}
        catch(OperationCanceledException){return new(commitStarted?CustomerImportExecutionStatus.CommitUnknown:CustomerImportExecutionStatus.CancelledBeforeCommit);}
        catch(DbUpdateConcurrencyException){return new(commitStarted?CustomerImportExecutionStatus.CommitUnknown:CustomerImportExecutionStatus.StalePreview,Code:"ConcurrencyConflict");}
        catch(DatabaseStartupException){return new(commitStarted?CustomerImportExecutionStatus.CommitUnknown:CustomerImportExecutionStatus.SchemaUnavailable,Code:"InstallationNotReady");}
        catch(SqliteException error) when(error.SqliteErrorCode is 5 or 6)
        {return new(commitStarted?CustomerImportExecutionStatus.CommitUnknown:CustomerImportExecutionStatus.Failed,Code:"DatabaseBusy");}
        catch(Exception error) when(error is DbUpdateException or SqliteException or InvalidOperationException or IOException or ArgumentException or JsonException)
        {
            return new(commitStarted?CustomerImportExecutionStatus.CommitUnknown:CustomerImportExecutionStatus.Failed,
                Code:commitStarted?"LookUpSameOperation":"BatchRolledBack");
        }
    }

    internal static async Task<Capabilities> Authorize(BillingDbContext db,Guid installation,Guid company,
        AuthenticatedIdentity actor,CancellationToken ct)
    {
        var status=await ScopedAccess.VerifyAsync(db,installation,actor,ct);
        if(status!=CompanyOutcome.Success)
            throw Stop(status==CompanyOutcome.SessionRequired?CustomerImportExecutionStatus.SessionRequired:
                CustomerImportExecutionStatus.SchemaUnavailable,"InstallationOrSessionUnavailable");
        var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct);
        var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,company,ct);
        bool Can(string capability)=>admin || grants!.Contains(capability);
        if(!Can("Customer.View") || !await db.Set<Company>().AnyAsync(c=>c.Id==company && c.IsActive,ct))
            throw Stop(CustomerImportExecutionStatus.Forbidden,"CompanyOrCustomerAccessRequired");
        if(!await CustomerImportSchema.IsReadyAsync(db,ct))
            throw Stop(CustomerImportExecutionStatus.SchemaUnavailable,"CustomerImportSchemaUnavailable");
        if(!Can("CustomerImport.View"))
            throw Stop(CustomerImportExecutionStatus.Forbidden,"ImportAccessRequired");
        return new(Can("Customer.Create") && Can("CustomerImport.Insert"),Can("Customer.Edit") && Can("CustomerImport.Update"),
            Can("CustomerImport.Resolve"),Can("CustomerImport.ViewHistory"),Can("CustomerImport.ExportValidation"));
    }

    internal static async Task<CustomerImportExecutionResult> ReadCommittedReceipt(BillingDbContext db,CustomerImportBatch prior,
        AuthenticatedIdentity actor,Capabilities authorization,string? requestFingerprint,CancellationToken ct)
    {
        if(prior.ActorId!=actor.UserId || prior.Inserted>0 && !authorization.Insert ||
            prior.Updated+prior.Unchanged>0 && !authorization.Update)
            throw Stop(CustomerImportExecutionStatus.Forbidden,"OperationAccessRequired");
        if(prior.Status!="Completed" || prior.AuditEventId is not Guid auditId || prior.CompletedUtc is null)
            throw Stop(CustomerImportExecutionStatus.OperationConflict,"OperationAlreadyExists");
        var data=await db.Set<AuditEvent>().AsNoTracking().Where(a=>a.Id==auditId && a.CompanyId==prior.CompanyId &&
            a.ActorUserId==actor.UserId && a.RecordType=="CustomerImportBatch" && a.Action=="CustomerImportCompleted")
            .Select(a=>a.ChangesJson).SingleOrDefaultAsync(ct);
        if(data is null) throw Stop(CustomerImportExecutionStatus.OperationConflict,"OperationEvidenceUnavailable");
        using var json=JsonDocument.Parse(data);
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("RequestFingerprint",out var hash) ||
            hash.ValueKind!=JsonValueKind.String || hash.GetString() is not { } savedHash ||
            !CustomerImportExecutionService.ValidHash(savedHash) || requestFingerprint is not null && savedHash!=requestFingerprint)
            throw Stop(CustomerImportExecutionStatus.OperationConflict,"OperationFingerprintMismatch");
        if(!root.TryGetProperty("MappingWrites",out var maps) || maps.ValueKind!=JsonValueKind.Number || !maps.TryGetInt32(out var mapCount) ||
            !root.TryGetProperty("BaselineWrites",out var baselines) || baselines.ValueKind!=JsonValueKind.Number ||
            !baselines.TryGetInt32(out var baselineCount) || mapCount<0 || baselineCount<0)
            throw Stop(CustomerImportExecutionStatus.OperationConflict,"OperationEvidenceUnavailable");
        return new(CustomerImportExecutionStatus.Completed,
            Receipt(prior,mapCount,baselineCount),Replayed:true);
    }

    private static CustomerImportReceipt Receipt(CustomerImportBatch batch,int maps,int baselines)=>
        new(batch.Id,batch.CompanyId,batch.OperationId,batch.CompletedUtc!.Value,batch.Inserted,batch.Updated,
            batch.Unchanged,batch.Skipped,batch.Invalid,batch.Blocked,batch.Rejected,batch.Failed,maps,baselines);
    private static IEnumerable<LegacyCustomerIdentity> Order(IEnumerable<LegacyCustomerIdentity> ids)=>
        ids.OrderBy(i=>i.SourceSystem,StringComparer.Ordinal).ThenBy(i=>i.CompanyCode,StringComparer.Ordinal)
            .ThenBy(i=>i.CustomerCode,StringComparer.Ordinal);
    private static bool ValidOpening(CustomerOpeningBalanceDraft draft)=>CustomerRules.ValidMoney(draft.Amount) &&
        (draft.Amount==0?draft.Nature=="Zero":(draft.Nature is "Debit" or "Credit") && draft.AsOfDate is not null);
    private static string? SafeFileName(string value)=>value.Length is >=1 and <=255 &&
        !value.Any(c=>char.IsControl(c) || c is '/' or '\\' or ':')?value:null;
    private static void Count(CustomerImportBatch b,string status,int count)
    {
        switch(status)
        {
            case "Inserted": b.Inserted=count;break;
            case "Updated": b.Updated=count;break;
            case "Unchanged": b.Unchanged=count;break;
            case "Skipped": b.Skipped=count;break;
            case "Invalid": b.Invalid=count;break;
            case "Blocked": b.Blocked=count;break;
            case "Rejected": b.Rejected=count;break;
            default: throw new InvalidOperationException("Unexpected import outcome.");
        }
    }
    private static CustomerImportOutcome Outcome(CustomerImportBatch b,ImportDestinationRow row,Guid? customer,string outcome,
        string normalized,string[] fields)=>new()
    {
        Id=Guid.NewGuid(),CompanyId=b.CompanyId,BatchId=b.Id,SourceSystem=b.SourceSystem,
        LegacyCompanyCode=row.Source.Identity.CompanyCode,LegacyCustomerCode=row.Source.Identity.CustomerCode,
        SourceYear=row.Source.SelectedYear?.StartYear,SourceRowsJson=JsonSerializer.Serialize(row.Source.SourceRows.Select(r=>new {r.Worksheet,r.Row})),
        CandidateFingerprint=row.Source.Fingerprint,NormalizedSourceFingerprint=normalized,CustomerId=customer,
        ProposedAction=row.Action.ToString(),Outcome=outcome,ChangedFieldsJson=JsonSerializer.Serialize(fields),
        EvidenceFingerprint=row.EvidenceFingerprint
    };
    private static AuditEvent Audit(CustomerImportBatch b,string type,Guid record,string action,object details)=>new()
    {
        CompanyId=b.CompanyId,ActorUserId=b.ActorId,ActorKind="User",RecordId=record.ToString("D"),
        RecordType=type,Action=action,ChangesJson=JsonSerializer.Serialize(details)
    };
    internal sealed record Capabilities(bool Insert,bool Update,bool Resolve,bool History,bool Export);
    internal sealed class Stopped(CustomerImportExecutionStatus status,string code):Exception(code)
    {
        public CustomerImportExecutionStatus Status {get;}=status;
        public string Code {get;}=code;
    }
    private static Stopped Stop(CustomerImportExecutionStatus status,string code)=>new(status,code);
    private sealed record Acceptance(LegacyCustomerIdentity Identity,Guid Customer,LegacyCustomerIdentityMap? Existing,
        CustomerImportOutcome Outcome,IReadOnlyList<ImportAcceptedField> Fields);
}
