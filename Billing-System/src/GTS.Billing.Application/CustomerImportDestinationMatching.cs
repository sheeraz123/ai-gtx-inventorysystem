using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public static class CustomerImportDestinationMatching
{
    public const string Rules="customer-destination-preview-v1";
    public const string UnsupportedTelephoneReason="Legacy alternate telephone supplied without an identified contact.";

    public static CustomerValidation ValidateInsert(string code,LegacyCustomerMasterCandidate master,string registration,string? gstState,
        out IReadOnlyList<string> omissions)
    {
        var address=ProposedAddress(master,null);
        var draft=new CustomerDraft {Code=code,LegalName=master.LegalName??"",Mobile=master.Mobile.Value,
            Gstin=master.Gstin.Value,Pan=master.Pan.Value,RegistrationType=registration,GstStateCode=gstState,
            Addresses=address is null?[]:[address with
            {
                Label="Billing and shipping",AddressType="Both",IsDefaultBilling=true,IsDefaultShipping=true
            }]};
        var validation=CustomerRules.Validate(draft);
        var omitted=new List<string>();
        if(validation.Errors.TryGetValue("Mobile",out var mobileError))
        {
            omitted.Add($"Mobile: {mobileError}");
            draft=draft with {Mobile=null};
        }
        var addressErrors=validation.Errors.Where(e=>e.Key.StartsWith("Addresses[0].",StringComparison.Ordinal)).ToArray();
        if(addressErrors.Length>0)
        {
            omitted.Add("Billing address: "+string.Join(" ",addressErrors.Select(e=>$"{e.Key["Addresses[0].".Length..]}: {e.Value}")));
            draft=draft with {Addresses=[]};
        }
        if(master.Phone.Value is not null) omitted.Add(UnsupportedTelephoneReason);
        omissions=omitted;
        return CustomerRules.Validate(draft);
    }

    public static ImportDestinationPreview Build(ImportDestinationRequest request,ImportDestinationSnapshot destination,
        CancellationToken ct)
    {
        var customers=destination.Customers.OrderBy(c=>c.Id).Select(c=>c with
        {
            Addresses=c.Addresses.OrderBy(a=>a.Id).ToArray(),
            Contacts=c.Contacts.OrderBy(a=>a.Id).ToArray()
        }).ToArray();
        var byId=customers.ToDictionary(c=>c.Id);
        var byCode=customers.ToLookup(c=>Text(c.Code),StringComparer.Ordinal);
        var byGstin=customers.ToLookup(c=>Gstin(c.Gstin),StringComparer.Ordinal);
        var byPan=customers.ToLookup(c=>Pan(c.Pan),StringComparer.Ordinal);
        var byAddress=customers.SelectMany(c=>c.Addresses.Where(a=>a.IsActive && a.AddressType is "Billing" or "Both")
            .Select(a=>new {Key=AddressKey(a.Line1,a.City),Customer=c})).Where(a=>a.Key is not null)
            .ToLookup(a=>a.Key,a=>a.Customer);
        var byPhone=customers.SelectMany(c=>c.Contacts.SelectMany(x=>new[]{x.AlternatePhone,x.Mobile}).Append(c.Mobile)
            .Select(Phone).Where(x=>x is not null).Distinct().Select(x=>(Number:x,Customer:c)))
            .ToLookup(x=>x.Number,x=>x.Customer,StringComparer.Ordinal);
        var allEvidence=Hash(new {Rules,destination.Company,destination.CanCreate,destination.CanEdit,
            destination.CanSearchGstin,destination.CanResolve,customers,
            MappedCustomerIds=destination.MappedCustomerIds?.Order().ToArray()});
        var decisions=(request.Decisions??[]).ToLookup(d=>d.CandidateFingerprint,StringComparer.Ordinal);
        var used=new HashSet<ImportDestinationDecision>();
        var rows=new List<ImportDestinationRow>();
        foreach(var source in request.Source.Candidates.OrderBy(x=>x.Identity.SourceSystem,StringComparer.Ordinal)
            .ThenBy(x=>x.Identity.CompanyCode,StringComparer.Ordinal).ThenBy(x=>x.Identity.CustomerCode,StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var key=new ImportMappingKey(request.CompanyId,source.Identity);
            var lookup=destination.Mappings.GetValueOrDefault(key,new(ImportMappingState.Unavailable));
            var master=source.Master;
            var map=lookup.Mapping;
            var plan=new Plan(request,source,destination,lookup,allEvidence,decisions[source.Fingerprint].ToArray(),used);
            if(source.Status!=LegacySourceStatus.ReadyForDestinationMatching || master is null)
            {
                rows.Add(plan.Result(source.Status switch
                {
                    LegacySourceStatus.Invalid=>ImportProposalAction.Invalid,
                    LegacySourceStatus.Blocked=>ImportProposalAction.Blocked,
                    LegacySourceStatus.Skipped=>ImportProposalAction.Skipped,
                    _=>ImportProposalAction.ReviewRequired
                }));
                continue;
            }
            if(plan.ShouldSkip()){rows.Add(plan.Result(ImportProposalAction.Skipped));continue;}
            if(lookup.State is ImportMappingState.SchemaUnavailable or ImportMappingState.Unavailable or ImportMappingState.Inconsistent ||
                (lookup.State==ImportMappingState.Found && (map is null || map.Key!=key ||
                    !byId.ContainsKey(map.CustomerId) || source.SelectedYear is null ||
                    map.LastAcceptedYear.StartYear>source.SelectedYear.StartYear || string.IsNullOrWhiteSpace(map.LastAcceptedFingerprint))) ||
                (lookup.State!=ImportMappingState.Found && map is not null))
            {
                plan.Issue(ImportDestinationIssue.Mapping,"Legacy identity","Mapping evidence is missing, inconsistent or newer than the selected source.");
                rows.Add(plan.Result(ImportProposalAction.Blocked));continue;
            }

            var gst=master.Gstin.State==ImportCandidateState.Candidate?Gstin(master.Gstin.Value):null;
            var pan=master.Pan.State==ImportCandidateState.Candidate?Pan(master.Pan.Value):null;
            var code=Text(source.Identity.CustomerCode);
            var codeMatches=byCode[code].ToArray();
            var gstMatches=gst is null?[]:byGstin[gst].ToArray();
            plan.ExactGstinCandidates=gstMatches.Length;
            plan.ExactCodeCandidates=codeMatches.Length;
            var shared=gst is not null && source.SharedGstinFindings.Any(x=>x.Gstin==gst);
            var mapped=map is null?null:byId[map.CustomerId];
            bool Contradicts(ImportDestinationCustomer c)=>Different(gst,Gstin(c.Gstin)) || Different(pan,Pan(c.Pan)) ||
                (gst is not null && Pan(c.Pan) is { } targetPan && gst.Substring(2,10)!=targetPan) ||
                (pan is not null && Gstin(c.Gstin) is { } targetGst && targetGst.Substring(2,10)!=pan);
            bool SameName(ImportDestinationCustomer c)=>Name(master.LegalName)==Name(c.LegalName);
            var strong=codeMatches.Concat(gstMatches).Concat(mapped is null?[]:[mapped]).DistinctBy(c=>c.Id).ToArray();
            if(codeMatches.Length>1 || mapped is not null && (Contradicts(mapped) ||
                codeMatches.Any(x=>x.Id!=mapped.Id) || gstMatches.Length>0 && gstMatches.All(x=>x.Id!=mapped.Id)) ||
                codeMatches.Length==1 && (Contradicts(codeMatches[0]) || gstMatches.Length>0 && gstMatches.All(x=>x.Id!=codeMatches[0].Id)))
            {
                plan.SetOptions(strong);
                plan.Issue(ImportDestinationIssue.IdentityDisagreement,"Customer identity","Mapping, customer code or tax identity evidence disagrees.",strong.Select(x=>x.Id));
                rows.Add(plan.Result(ImportProposalAction.Blocked));continue;
            }

            var codeMatch=codeMatches.SingleOrDefault();
            ImportDestinationCustomer? selected=mapped;
            if(selected is null && gstMatches.Length==1 && !shared && !Contradicts(gstMatches[0])) selected=gstMatches[0];
            if(selected is null && codeMatch is not null && SameName(codeMatch) &&
                (gstMatches.Length==0 || gstMatches.Any(c=>c.Id==codeMatch.Id))) selected=codeMatch;
            if(selected is not null && !SameName(selected) && mapped is null && codeMatch is not null && gstMatches.Length==0)
                selected=null;

            if(selected is null)
            {
                var secondary=(pan is null?Enumerable.Empty<ImportDestinationCustomer>():byPan[pan])
                    .Concat(Phone(master.Mobile.Value) is { } mobile?byPhone[mobile]:[])
                    .Concat(Phone(master.Phone.Value) is { } phone?byPhone[phone]:[])
                    .Concat(AddressKey(master.BillingAddress,master.City.City) is { } address?byAddress[address]:[])
                    .DistinctBy(c=>c.Id).ToArray();
                if(strong.Length>0 || secondary.Length>0 || shared)
                {
                    var options=strong.Concat(secondary).DistinctBy(c=>c.Id).ToArray();
                    plan.SetOptions(options);
                    var eligible=strong.Where(c=>!Contradicts(c) &&
                        (SameName(c) || !shared && gstMatches.Length==1 && gstMatches[0].Id==c.Id) &&
                        (!shared || codeMatch?.Id==c.Id)).Select(c=>c.Id).ToArray();
                    var issue=plan.Issue(shared || gstMatches.Length>1?ImportDestinationIssue.AmbiguousGstin:
                        options.Length>1?ImportDestinationIssue.IdentityDisagreement:ImportDestinationIssue.SecondaryEvidence,
                        "Customer match","Customer identity could not be matched uniquely. No insert or update will be made.",eligible);
                    selected=plan.Select(issue,ImportDestinationDecisionKind.SelectCustomer,eligible) is Guid id?byId[id]:null;
                    if(selected is null)
                    {
                        rows.Add(plan.Result(ImportProposalAction.Blocked));continue;
                    }
                    plan.MatchMethod="Reviewed match";
                }
            }
            if(selected is null)
            {
                var proposal=plan.DescribeInsert(master);
                rows.Add(plan.Result(proposal));
                continue;
            }
            if(map?.CustomerId!=selected.Id && destination.MappedCustomerIds?.Contains(selected.Id)==true)
            {
                plan.Issue(ImportDestinationIssue.Mapping,"Legacy identity",
                    "The matched customer already belongs to a different legacy identity. This record will be excluded.",
                    reasonCode:"DESTINATION_ALREADY_MAPPED");
                rows.Add(plan.Result(ImportProposalAction.Blocked));
                continue;
            }
            // Rejecting a proposed match does not authorize an insert with the same identity.
            plan.MatchMethod??=mapped is not null?"Legacy identity mapping":
                gstMatches.Length==1 && !shared && gstMatches[0].Id==selected.Id?"Unique GSTIN":"Customer code and name";
            var matchIssue=plan.Issue(ImportDestinationIssue.SecondaryEvidence,"Accept or reject match",
                "The proposed customer is based on the available identity evidence.",[selected.Id],requiresResolution:false);
            if(plan.RejectMatch(matchIssue,selected.Id))
            {
                rows.Add(plan.Result(ImportProposalAction.ReviewRequired,selected));continue;
            }
            rows.Add(plan.DescribeUpdate(master,selected,map));
        }

        var collidedCustomers=rows.Where(r=>r.CustomerId.HasValue).GroupBy(r=>r.CustomerId!.Value)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var collidedCodes=rows.Where(r=>r.Action==ImportProposalAction.Insert).GroupBy(r=>Text(r.Source.Identity.CustomerCode))
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        for(var i=0;i<rows.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            var row=rows[i];
            if(row.CustomerId is Guid target && collidedCustomers.Contains(target))
                rows[i]=Block(row,ImportDestinationIssue.ManyToOne,"Multiple source identities point to this destination customer.");
            else if(row.Action==ImportProposalAction.Insert && collidedCodes.Contains(Text(row.Source.Identity.CustomerCode)))
                rows[i]=Block(row,ImportDestinationIssue.CodeCollision,"Proposed source codes collide in this batch.");
        }
        var rejected=(request.Decisions??[]).Where(d=>!used.Contains(d)).ToArray();
        var rejectedCandidates=rejected.Select(d=>d.CandidateFingerprint).ToHashSet(StringComparer.Ordinal);
        for(var i=0;i<rows.Count;i++)
            if(rejectedCandidates.Contains(rows[i].Source.Fingerprint))
                rows[i]=Block(rows[i],ImportDestinationIssue.StaleDecision,"A decision could not be validated against the current preview.");
        int Count(ImportProposalAction action)=>rows.Count(x=>x.Action==action);
        var fingerprint=Hash(new {Rules,File=request.SourceFile.Sha256.ToUpperInvariant(),request.CompanyId,allEvidence,
            SourceStatus=request.Source.Summary,SourceIdentities=request.Source.InvalidIdentityRows.Select(r=>new{r.Worksheet,r.Row}),
            Rows=rows.Select(r=>new{r.Source.Identity,r.Source.Fingerprint,r.Action,r.CustomerId,r.CustomerVersion,r.EvidenceFingerprint,
                r.MappingState,r.Changes,r.Conflicts,r.AcceptedDecisions,r.BillingAddressId,r.ContactId,r.RequiresSameYearSourceReview}),Rejected=rejected});
        return new(destination.Company,destination.ObservedUtc,fingerprint,new(request.Source.Summary,
            Count(ImportProposalAction.Insert),Count(ImportProposalAction.Update),Count(ImportProposalAction.Unchanged),
            Count(ImportProposalAction.ReviewRequired),Count(ImportProposalAction.Invalid),Count(ImportProposalAction.Blocked),
            Count(ImportProposalAction.Skipped),rows.Count(r=>r.Conflicts.Any(c=>c.Issue is ImportDestinationIssue.AmbiguousGstin or ImportDestinationIssue.IdentityDisagreement)),
            rows.Count(r=>r.Conflicts.Any(c=>c.Issue==ImportDestinationIssue.ManyToOne)),
            rows.Count(r=>r.CustomerStatus is not null && r.CustomerStatus!="Active")),
            rows,request.Source.InvalidIdentityRows,request.Source.Diagnostics,request.Source.SharedGstinFindings,
            destination.CanSearchGstin,rows.All(r=>r.MappingState is ImportMappingState.Found or ImportMappingState.NoMapping),rejected);
    }

    private sealed class Plan(ImportDestinationRequest request,LegacyCustomerConsolidated source,
        ImportDestinationSnapshot destination,ImportMappingLookup mapping,string destinationEvidence,
        ImportDestinationDecision[] decisions,HashSet<ImportDestinationDecision> used)
    {
        private readonly List<ImportDestinationConflict> conflicts=[];
        private readonly List<ImportDestinationDecision> accepted=[];
        private readonly List<ImportFieldChange> changes=[];
        private IReadOnlyList<ImportMatchOption> options=[];
        private Guid? billingAddressId;
        private Guid? contactId;
        private bool requiresSameYearSourceReview;
        private readonly string evidence=Hash(new {Rules,request.CompanyId,File=request.SourceFile.Sha256.ToUpperInvariant(),
            source.Identity,source.Fingerprint,destinationEvidence,mapping.State,Mapping=mapping.Mapping is { } saved
                ?new{saved.Key,saved.CustomerId,saved.LastAcceptedYear,saved.LastAcceptedFingerprint,saved.Version,
                    saved.BatchId,saved.OutcomeId,saved.AcceptedUtc,
                    Fields=saved.AcceptedFields.OrderBy(f=>f.Key,StringComparer.Ordinal)}:null});

        public string? MatchMethod {get;set;}
        public int ExactGstinCandidates {get;set;}
        public int ExactCodeCandidates {get;set;}

        public bool ShouldSkip()
        {
            var issue=Issue(ImportDestinationIssue.SecondaryEvidence,"Skip identity","Skip this identity in the preview.",[],
                requiresResolution:false);
            var decision=Find(issue,ImportDestinationDecisionKind.Skip,null);
            return decision is {ChildId:null} && Apply(decision);
        }

        public bool RejectMatch(ImportDestinationConflict issue,Guid customer)
        {
            var decision=Find(issue,ImportDestinationDecisionKind.RejectMatch,customer);
            return decision is {ChildId:null} && Reason(decision) && Apply(decision);
        }

        public void SetOptions(IEnumerable<ImportDestinationCustomer> customers)=>options=customers.OrderBy(c=>c.Id)
            .Select(c=>new ImportMatchOption(c.Id,c.Code,c.LegalName,c.Status,c.Version)).ToArray();

        public Guid? Select(ImportDestinationConflict issue,ImportDestinationDecisionKind kind,IEnumerable<Guid> eligible,Guid? customer=null)
        {
            var decision=Find(issue,kind,customer,choosingCustomer:kind==ImportDestinationDecisionKind.SelectCustomer);
            if(decision is null || !Reason(decision)) return null;
            if(kind==ImportDestinationDecisionKind.SelectCustomer && decision.ChildId is not null) return null;
            var id=kind==ImportDestinationDecisionKind.SelectCustomer?decision.CustomerId:decision.ChildId;
            return id.HasValue && issue.Choices.Contains(id.Value) && eligible.Contains(id.Value) && Apply(decision)?id:null;
        }

        public ImportProposalAction DescribeInsert(LegacyCustomerMasterCandidate master)
        {
            if(!destination.CanCreate)
            {
                Issue(ImportDestinationIssue.Permission,"Insert","Customer Create permission is required.");
                return ImportProposalAction.Blocked;
            }
            var registration="Unregistered";
            string? gstState=null;
            if(master.Gstin.Value is not null)
            {
                gstState=master.Gstin.Value[..2];
                if(!CompanyRules.States.ContainsKey(gstState))
                {
                    Issue(ImportDestinationIssue.Validation,"GST registration","The source GSTIN state is unavailable in the state master.");
                    return ImportProposalAction.Invalid;
                }
                registration="Regular";
                changes.Add(new("GST registration type",null,registration,null,
                    ImportFieldComparison.BaselineUnavailable,false,"Import default when registration type is missing"));
                changes.Add(new("GST registration state",null,gstState,source.FieldSources.GetValueOrDefault("Gstin"),
                    ImportFieldComparison.BaselineUnavailable,false,"Derived from the validated GSTIN state code"));
            }
            var validation=ValidateInsert(source.Identity.CustomerCode,master,registration,gstState,out var omissions);
            if(validation.Errors.Count>0)
            {
                Issue(ImportDestinationIssue.Validation,"Insert","The proposed customer or billing address fails Customer Master validation.",
                    reasonCode:"CUSTOMER_MASTER_VALIDATION",validationFields:Fields(validation.Errors.Keys));
                return ImportProposalAction.Invalid;
            }
            AddInsertFields(master,validation.Value);
            foreach(var omission in omissions)
                changes.Add(new("Optional field omitted",null,null,null,ImportFieldComparison.BaselineUnavailable,false,omission));
            return conflicts.Any(c=>c.RequiresResolution)?ImportProposalAction.ReviewRequired:ImportProposalAction.Insert;
        }

        public ImportDestinationRow DescribeUpdate(LegacyCustomerMasterCandidate master,ImportDestinationCustomer customer,ImportMapping? saved)
        {
            requiresSameYearSourceReview=saved is not null && source.SelectedYear?.StartYear==saved.LastAcceptedYear.StartYear &&
                CustomerImportExecutionService.Hash(master)!=saved.LastAcceptedFingerprint;
            var baseline=saved?.AcceptedFields;
            void Field(string field,string? current,string? incoming,string sourceField,bool sensitive=false,Guid? child=null)
            {
                var key=CustomerImportFieldEvidence.Key(field,child);
                var comparison=Compare(saved,key,current,incoming);
                if(Same(current,incoming))
                {
                    if(baseline?.ContainsKey(key)==true)
                        changes.Add(new(field,current,current,source.FieldSources.GetValueOrDefault(sourceField),
                            comparison,false,"No write proposed",child,incoming));
                    return;
                }
                if(incoming is null || comparison==ImportFieldComparison.NoChange)
                {
                    changes.Add(new(field,current,current,source.FieldSources.GetValueOrDefault(sourceField),comparison,false,
                        incoming is null?"Blank source preserves destination":"Accepted source and destination baselines are unchanged",child,incoming));
                    return;
                }
                var review=sensitive || comparison is ImportFieldComparison.DestinationOnly or
                    ImportFieldComparison.ConflictingChanges || comparison==ImportFieldComparison.BaselineUnavailable && current is not null;
                if(review)
                {
                    var issue=Issue(ImportDestinationIssue.FieldChange,key,"Review the proposed field change and its prior import baseline.",
                        child is Guid childId?[childId]:[],retain:false);
                    var preserve=Find(issue,ImportDestinationDecisionKind.PreserveField,customer.Id);
                    var accept=Find(issue,ImportDestinationDecisionKind.AcceptField,customer.Id);
                    if(preserve is not null && accept is not null)
                    {
                        Retain(issue);
                    }
                    else if(preserve is not null && preserve.ChildId==child && (!sensitive || Reason(preserve)) && Apply(preserve))
                    {
                        changes.Add(new(field,current,current,source.FieldSources.GetValueOrDefault(sourceField),comparison,false,
                            "Preserved by review",child,incoming));
                        return;
                    }
                    else if(accept is not null && accept.ChildId==child && (!sensitive || Reason(accept)) && Apply(accept))
                        review=false;
                    else if(!sensitive && preserve is null && accept is null)
                    {
                        changes.Add(new(field,current,current,source.FieldSources.GetValueOrDefault(sourceField),comparison,false,
                            "Existing optional value preserved",child,incoming));
                        return;
                    }
                    else Retain(issue);
                }
                changes.Add(new(field,current,incoming,source.FieldSources.GetValueOrDefault(sourceField),comparison,review,
                    "Candidate",child,incoming));
            }
            var incomingGstin=customer.RegistrationType is "Unregistered" or "Consumer"?null:master.Gstin.Value;
            var validated=CustomerRules.Validate(new CustomerDraft {Code=customer.Code,LegalName=master.LegalName??customer.LegalName,
                Status=customer.Status,RegistrationType=customer.RegistrationType,Mobile=master.Mobile.Value??customer.Mobile,
                Gstin=incomingGstin??customer.Gstin,Pan=master.Pan.Value??customer.Pan,GstStateCode=customer.GstStateCode});
            var mandatoryErrors=validated.Errors.Keys.Where(key=>key!="Mobile").ToArray();
            if(mandatoryErrors.Length!=0 || Different(Pan(validated.Value.Pan),
                Gstin(validated.Value.Gstin) is string g?g.Substring(2,10):null))
                Issue(ImportDestinationIssue.Validation,"Customer","The proposed customer identity or master fields require validation review.",
                    reasonCode:"CUSTOMER_MASTER_VALIDATION",validationFields:Fields(mandatoryErrors.Concat(
                        Different(Pan(validated.Value.Pan),Gstin(validated.Value.Gstin) is string tax?tax.Substring(2,10):null)
                            ?new[]{"PAN/GSTIN consistency"}:[])));
            Field("Legal name",customer.LegalName,master.LegalName,"LegalName",true);
            Field("GSTIN",customer.Gstin,incomingGstin,"Gstin",true);
            Field("PAN",customer.Pan,master.Pan.Value,"Pan",true);
            Field("Mobile",customer.Mobile,validated.Errors.ContainsKey("Mobile")?null:master.Mobile.Value,"Mobile");

            if(HasAddress(master))
            {
                var billing=customer.Addresses.Where(a=>a.IsActive && a.AddressType is "Billing" or "Both").ToArray();
                var exact=billing.Where(a=>AddressMatches(a,master)).ToArray();
                var address=exact.Length==1?exact[0]:null;
                if(address is null && billing.Length>0)
                {
                    var eligibleBilling=billing.Where(a=>a.AddressType=="Billing").ToArray();
                    var issue=Issue(ImportDestinationIssue.BillingAddress,"Billing address",
                        "Choose the existing billing address to review. Shared billing/shipping addresses are protected.",
                        eligibleBilling.Select(a=>a.Id!.Value),retain:false,
                        choiceLabels:eligibleBilling.OrderBy(a=>a.Id).ToDictionary(a=>a.Id!.Value,a=>$"{a.Label} · {a.Line1} · {a.City}"));
                    var id=Select(issue,ImportDestinationDecisionKind.SelectBillingAddress,
                        eligibleBilling.Select(a=>a.Id!.Value),customer.Id);
                    address=billing.SingleOrDefault(a=>a.Id==id);
                }
                if(address is not null || billing.Length==0 &&
                    !customer.Addresses.Any(a=>!a.IsActive && a.AddressType is "Billing" or "Both"))
                {
                    billingAddressId=address?.Id;
                    var proposed=ProposedAddress(master,address)!;
                    var addressValidation=CustomerRules.ValidateAddress(proposed);
                    if(addressValidation.Errors.Count==0 && (address is not {AddressType:"Both"} || AddressMatches(address,master)))
                    {
                        Field("Billing address line",address?.Line1,master.BillingAddress,"BillingAddress",child:address?.Id);
                        Field("Billing city",address?.City,master.City.City,"City",child:address?.Id);
                        Field("Billing PIN",address?.PostalCode,master.City.PossiblePin,"Pin",child:address?.Id);
                        Field("Billing state",address?.StateCode,master.StateCode,"StateCode",child:address?.Id);
                    }
                }
            }
            if(master.Phone.Value is { } telephone)
            {
                var contacts=customer.Contacts.Where(c=>c.IsActive).ToArray();
                var exact=contacts.Where(c=>Phone(c.AlternatePhone)==Phone(telephone)).ToArray();
                if(exact.Length==1) contactId=exact[0].Id;
                if(exact.Length!=1)
                {
                    var issue=Issue(ImportDestinationIssue.Contact,"Contact telephone",
                        "No unique existing contact matches. Select an eligible contact for review.",contacts.Select(c=>c.Id!.Value),retain:false,
                        choiceLabels:contacts.OrderBy(c=>c.Id).ToDictionary(c=>c.Id!.Value,c=>$"{c.Name} · {c.AlternatePhone ?? c.Mobile}"));
                    var id=Select(issue,ImportDestinationDecisionKind.SelectContact,contacts.Select(c=>c.Id!.Value),customer.Id);
                    if(contacts.SingleOrDefault(c=>c.Id==id) is { } contact)
                    {
                        contactId=contact.Id;
                        Field("Contact alternate telephone",contact.AlternatePhone,telephone,"Phone",true,contact.Id);
                    }
                }
            }
            if(changes.Any(x=>!Same(x.Existing,x.Proposed)) && !destination.CanEdit)
            {
                Issue(ImportDestinationIssue.Permission,"Update","Customer Edit permission is required.");
                return Result(ImportProposalAction.Blocked,customer);
            }
            return Result(changes.Any(x=>x.ReviewRequired) || conflicts.Any(c=>c.RequiresResolution && !accepted.Any(d=>d.ConflictId==c.Id))
                ?ImportProposalAction.ReviewRequired:changes.Any(x=>!Same(x.Existing,x.Proposed))
                ?ImportProposalAction.Update:ImportProposalAction.Unchanged,customer);
        }

        private void AddInsertFields(LegacyCustomerMasterCandidate master,CustomerDraft validated)
        {
            void Add(string label,string? value,string field)
            {
                var row=field=="LegacyCode"?source.SelectedRows.FirstOrDefault():source.FieldSources.GetValueOrDefault(field);
                if(value is not null) changes.Add(new(label,null,value,row,
                    ImportFieldComparison.BaselineUnavailable,false,"Candidate"));
            }
            Add("Requested customer code",source.Identity.CustomerCode,"LegacyCode");
            Add("Legal name",master.LegalName,"LegalName");
            Add("GSTIN",master.Gstin.Value,"Gstin");Add("PAN",master.Pan.Value,"Pan");
            Add("Mobile",validated.Mobile,"Mobile");
            if(validated.Addresses.SingleOrDefault() is { } address)
            {
                Add("Billing address line",address.Line1,"BillingAddress");Add("Billing city",address.City,"City");
                Add("Billing PIN",address.PostalCode,"Pin");Add("Billing state",address.StateCode,"StateCode");
            }
        }

        public ImportDestinationConflict Issue(ImportDestinationIssue issue,string scope,string message,
            IEnumerable<Guid>? choices=null,bool retain=true,bool requiresResolution=true,
            IReadOnlyDictionary<Guid,string>? choiceLabels=null,string? reasonCode=null,IReadOnlyList<string>? validationFields=null)
        {
            var item=new ImportDestinationConflict(Hash(new {evidence,issue,scope}),issue,scope,message,
                (choices??[]).Distinct().Order().ToArray(),requiresResolution,choiceLabels,reasonCode,validationFields);
            if(retain) Retain(item);
            return item;
        }
        public void Retain(ImportDestinationConflict item)=>conflicts.Add(item);
        private ImportDestinationDecision? Find(ImportDestinationConflict conflict,ImportDestinationDecisionKind kind,Guid? customer,
            bool choosingCustomer=false)
        {
            var choices=decisions.Where(d=>d.ConflictId==conflict.Id && d.Kind==kind && d.CompanyId==request.CompanyId &&
                d.SourceFileFingerprint.Equals(request.SourceFile.Sha256,StringComparison.OrdinalIgnoreCase) &&
                d.EvidenceFingerprint==evidence &&
                (kind==ImportDestinationDecisionKind.ConfirmRegistrationType || d.RegistrationType is null) &&
                (choosingCustomer?d.CustomerId is not null:d.CustomerId==customer)).Take(2).ToArray();
            return choices.Length==1?choices[0]:null;
        }
        private bool Apply(ImportDestinationDecision decision)
        {
            if(!used.Add(decision)) return false;
            accepted.Add(decision);
            return true;
        }
        public ImportDestinationRow Result(ImportProposalAction action,ImportDestinationCustomer? customer=null)=>
            new(source,action,customer?.Id,customer?.Code,customer?.Status,customer?.Version,mapping.State,evidence,
                changes,conflicts,accepted,options,billingAddressId,contactId,requiresSameYearSourceReview,MatchMethod,
                ExactGstinCandidates,ExactCodeCandidates);
        private static string[] Fields(IEnumerable<string> fields)=>fields.Order(StringComparer.Ordinal).ToArray();
    }

    private static ImportDestinationRow Block(ImportDestinationRow row,ImportDestinationIssue issue,string message)=>row with
    {
        Action=ImportProposalAction.Blocked,Conflicts=[..row.Conflicts,new(Hash(new{row.EvidenceFingerprint,issue}),issue,"Batch",message,[])]
    };

    private static ImportFieldComparison Compare(ImportMapping? mapping,string key,string? current,string? incoming)
    {
        if(mapping is null || !mapping.AcceptedFields.TryGetValue(key,out var accepted) ||
            accepted.RuleVersion!=CustomerImportFieldEvidence.RuleVersion)
            return Same(current,incoming)?ImportFieldComparison.NoChange:ImportFieldComparison.BaselineUnavailable;
        var currentChanged=accepted.DestinationValueFingerprint!=CustomerImportFieldEvidence.Fingerprint(mapping.Key,key,current);
        var sourceChanged=accepted.SourceValueFingerprint!=CustomerImportFieldEvidence.Fingerprint(mapping.Key,key,incoming);
        if(currentChanged && sourceChanged) return Same(current,incoming)?ImportFieldComparison.IdenticalConcurrentChange:ImportFieldComparison.ConflictingChanges;
        if(currentChanged) return ImportFieldComparison.DestinationOnly;
        return sourceChanged?ImportFieldComparison.SourceOnly:ImportFieldComparison.NoChange;
    }

    private static bool HasAddress(LegacyCustomerMasterCandidate m)=>m.BillingAddress is not null ||
        m.City.City is not null || m.City.PossiblePin is not null || m.StateCode is not null || m.StateName is not null;
    private static bool AddressMatches(CustomerAddressDraft a,LegacyCustomerMasterCandidate m)=>
        m.BillingAddress is not null && m.City.City is not null && Same(a.Line1,m.BillingAddress) && Same(a.City,m.City.City) &&
        (m.City.PossiblePin is null || Same(a.PostalCode,m.City.PossiblePin)) && (m.StateCode is null || Same(a.StateCode,m.StateCode));
    private static CustomerAddressDraft? ProposedAddress(LegacyCustomerMasterCandidate m,CustomerAddressDraft? current)=>
        !HasAddress(m)?null:(current??new CustomerAddressDraft {Label="Billing",RecipientName=m.LegalName??""}) with
        {
            Line1=m.BillingAddress??current?.Line1??"",City=m.City.City??current?.City??"",
            PostalCode=m.City.PossiblePin??current?.PostalCode??"",StateCode=m.StateCode??current?.StateCode
        };

    private static bool Reason(ImportDestinationDecision d)=>d.Reason?.Trim() is {Length:>0 and <=500} r && !r.Any(char.IsControl);
    private static bool Different(string? a,string? b)=>a is not null && b is not null && !Same(a,b);
    private static bool Same(string? a,string? b)=>StringComparer.Ordinal.Equals(Text(a),Text(b));
    private static string? Text(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static (string Line,string City)? AddressKey(string? line,string? city)=>
        Text(line) is { } l && Text(city) is { } c?(l,c):null;
    private static string Name(string? value)=>CustomerRules.NormalizeName(value);
    private static string? Phone(string? value)=>CustomerRules.NormalizePhone(value) is {Length:>=7 and <=15} number?number:null;
    private static string? Gstin(string? value)=>Formatted(value,@"\A[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][0-9A-Z]Z[0-9A-Z]\z");
    private static string? Pan(string? value)=>Formatted(value,@"\A[A-Z]{5}[0-9]{4}[A-Z]\z");
    private static string? Formatted(string? value,string pattern)=>Text(value) is {Length:<=15} text &&
        Regex.IsMatch(text,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))?text:null;
    private static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
