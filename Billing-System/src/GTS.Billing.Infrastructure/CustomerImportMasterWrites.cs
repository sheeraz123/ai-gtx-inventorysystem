using GTS.Billing.Application;
using GTS.Billing.Domain;

namespace GTS.Billing.Infrastructure;

public sealed partial class CustomerImportExecutor
{
    private sealed record MasterWrite(Customer Customer,CustomerAddress? Billing,CustomerContact? Contact,string Outcome,string[] ChangedFields);

    private static MasterWrite ApplyMaster(BillingDbContext db,AuthenticatedIdentity actor,CustomerImportBatch batch,
        ImportDestinationRow row,IReadOnlyDictionary<Guid,Customer> customers,ILookup<Guid,CustomerAddress> addresses,
        ILookup<Guid,CustomerContact> contacts)
    {
        var master=row.Source.Master!;
        if(row.Action==ImportProposalAction.Insert)
        {
            var registration=row.Changes.SingleOrDefault(f=>f.Field=="GST registration type")?.Proposed;
            var gstState=row.Changes.SingleOrDefault(f=>f.Field=="GST registration state")?.Proposed;
            if(master.Gstin.Value is not null && (registration!="Regular" || gstState is null))
                throw Stop(CustomerImportExecutionStatus.Blocked,"InvalidInsertRegistration");
            var validated=CustomerImportDestinationMatching.ValidateInsert(row.Source.Identity.CustomerCode,master,
                registration??"Unregistered",gstState,out var omissions);
            if(validated.Errors.Count>0 || validated.Value.Code!=row.Source.Identity.CustomerCode)
                throw Stop(CustomerImportExecutionStatus.Blocked,"InvalidNewCustomer");
            var draft=validated.Value;
            var customer=new Customer
            {
                CompanyId=batch.CompanyId,Code=draft.Code,LegalName=draft.LegalName,
                NormalizedName=CustomerRules.NormalizeName(draft.LegalName),Pan=draft.Pan,Mobile=draft.Mobile,
                NormalizedMobile=CustomerRules.NormalizePhone(draft.Mobile),RegistrationType=draft.RegistrationType,
                Gstin=draft.Gstin,GstStateCode=draft.GstStateCode,
                CreatedByUserId=actor.UserId,UpdatedByUserId=actor.UserId
            };
            db.Add(customer);
            db.Add(CustomerStore.NewOpeningDraft(customer));
            CustomerAddress? billing=null;
            if(draft.Addresses.SingleOrDefault() is { } billingDraft)
            {
                billing=new CustomerAddress {CompanyId=batch.CompanyId,CustomerId=customer.Id};
                CopyBilling(billingDraft,billing);
                db.Add(billing);
            }
            return new(customer,billing,null,"Inserted",
                row.Changes.Where(f=>f.Proposed is not null).Select(f=>f.Field)
                    .Concat(omissions.Select(reason=>"Omitted: "+reason)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        }

        if(row.CustomerId is not Guid id || !customers.TryGetValue(id,out var existing) || row.CustomerVersion!=existing.Version)
            throw Stop(CustomerImportExecutionStatus.StalePreview,"CustomerVersionMismatch");
        var targetAddress=row.BillingAddressId is Guid addressId?addresses[id].SingleOrDefault(a=>a.Id==addressId):null;
        var targetContact=row.ContactId is Guid contactId?contacts[id].SingleOrDefault(a=>a.Id==contactId):null;
        if(row.BillingAddressId.HasValue && (targetAddress is null || !targetAddress.IsActive || targetAddress.AddressType is not ("Billing" or "Both")) ||
            row.ContactId.HasValue && (targetContact is null || !targetContact.IsActive))
            throw Stop(CustomerImportExecutionStatus.StalePreview,"CustomerChildUnavailable");

        var changed=row.Changes.Where(f=>f.Proposed is not null &&
            !StringComparer.Ordinal.Equals(f.Existing,f.Proposed)).ToDictionary(f=>f.Field,StringComparer.Ordinal);
        if(changed.Values.Any(f=>f.ReviewRequired))
            throw Stop(CustomerImportExecutionStatus.Blocked,"FieldReviewRequired");
        if(!changed.Keys.All(key=>key is "Legal name" or "GSTIN" or "PAN" or "Mobile" or "Billing address line" or
            "Billing city" or "Billing PIN" or "Billing state" or "Contact alternate telephone"))
            throw Stop(CustomerImportExecutionStatus.Blocked,"UnsupportedMasterField");

        string? Value(string key,string? existingValue)=>changed.TryGetValue(key,out var field)?field.Proposed:existingValue;
        var proposal=new CustomerDraft
        {
            Code=existing.Code,Status=existing.Status,RegistrationType=existing.RegistrationType,
            GstStateCode=existing.GstStateCode,LegalName=Value("Legal name",existing.LegalName)!,
            Gstin=Value("GSTIN",existing.Gstin),Pan=Value("PAN",existing.Pan),Mobile=Value("Mobile",existing.Mobile)
        };
        var validation=CustomerRules.Validate(proposal);
        if(validation.Errors.Keys.Any(key=>key!="Mobile" || changed.ContainsKey("Mobile")))
            throw Stop(CustomerImportExecutionStatus.Blocked,"InvalidUpdatedCustomer");
        var fields=new List<string>();
        var draftValue=validation.Value;
        void Change(string key,string? before,string? after,Action apply)
        {
            if(!changed.ContainsKey(key) || StringComparer.Ordinal.Equals(before,after)) return;
            apply();
            fields.Add(key);
        }
        Change("Legal name",existing.LegalName,draftValue.LegalName,()=>
        {
            existing.LegalName=draftValue.LegalName;
            existing.NormalizedName=CustomerRules.NormalizeName(draftValue.LegalName);
        });
        Change("GSTIN",existing.Gstin,draftValue.Gstin,()=>existing.Gstin=draftValue.Gstin);
        Change("PAN",existing.Pan,draftValue.Pan,()=>existing.Pan=draftValue.Pan);
        Change("Mobile",existing.Mobile,draftValue.Mobile,()=>
        {
            existing.Mobile=draftValue.Mobile;
            existing.NormalizedMobile=CustomerRules.NormalizePhone(draftValue.Mobile);
        });
        if(fields.Count>0)
        {
            existing.UpdatedUtc=DateTime.UtcNow;
            existing.UpdatedByUserId=actor.UserId;
        }

        var billingChanges=changed.Values.Where(f=>f.Field.StartsWith("Billing ",StringComparison.Ordinal)).ToArray();
        if(billingChanges.Length>0)
        {
            if(targetAddress?.AddressType=="Both" || billingChanges.Any(f=>f.ChildId!=targetAddress?.Id) ||
                targetAddress is null && addresses[id].Any(a=>a.IsActive && a.AddressType is "Billing" or "Both"))
                throw Stop(CustomerImportExecutionStatus.Blocked,"BillingTargetChangedOrProtected");
            var addressProposal=new CustomerAddressDraft
            {
                Label=targetAddress?.Label??"Billing",AddressType="Billing",RecipientName=targetAddress?.RecipientName??existing.LegalName,
                Line1=Value("Billing address line",targetAddress?.Line1)??"",City=Value("Billing city",targetAddress?.City)??"",
                PostalCode=Value("Billing PIN",targetAddress?.PostalCode)??"",StateCode=Value("Billing state",targetAddress?.StateCode),
                Country=targetAddress?.Country??"IN",IsDefaultBilling=targetAddress?.IsDefaultBilling??true
            };
            var (validated,error)=CustomerRules.ValidateAddress(addressProposal);
            if(error.Count>0) throw Stop(CustomerImportExecutionStatus.Blocked,"InvalidBillingAddress");
            if(targetAddress is null)
            {
                targetAddress=new CustomerAddress {CompanyId=batch.CompanyId,CustomerId=id};
                CopyBilling(validated,targetAddress);
                db.Add(targetAddress);
                fields.AddRange(billingChanges.Select(f=>f.Field));
            }
            else
            {
                Change("Billing address line",targetAddress.Line1,validated.Line1,()=>targetAddress.Line1=validated.Line1);
                Change("Billing city",targetAddress.City,validated.City,()=>targetAddress.City=validated.City);
                Change("Billing PIN",targetAddress.PostalCode,validated.PostalCode,()=>targetAddress.PostalCode=validated.PostalCode);
                Change("Billing state",targetAddress.StateCode,validated.StateCode,()=>
                {
                    targetAddress.StateCode=validated.StateCode;targetAddress.StateName=validated.StateName;
                });
            }
        }
        if(changed.TryGetValue("Contact alternate telephone",out var telephone))
        {
            if(targetContact is null || telephone.ChildId!=targetContact.Id)
                throw Stop(CustomerImportExecutionStatus.Blocked,"ContactTargetUnavailable");
            var validated=CustomerRules.Validate(proposal with {Contacts=[new CustomerContactDraft
            {
                Id=targetContact.Id,Name=targetContact.Name,Mobile=targetContact.Mobile,AlternatePhone=telephone.Proposed,
                IsActive=targetContact.IsActive,IsPrimary=targetContact.IsPrimary
            }]});
            if(validated.Errors.Count>0) throw Stop(CustomerImportExecutionStatus.Blocked,"InvalidContactTelephone");
            var phone=validated.Value.Contacts.Single().AlternatePhone;
            Change(telephone.Field,targetContact.AlternatePhone,phone,()=>targetContact.AlternatePhone=phone);
        }
        return new(existing,targetAddress,targetContact,fields.Count==0?"Unchanged":"Updated",
            fields.Order(StringComparer.Ordinal).ToArray());
    }

    private static void CopyBilling(CustomerAddressDraft draft,CustomerAddress address)
    {
        address.Label=draft.Label;address.AddressType=draft.AddressType;address.RecipientName=draft.RecipientName;
        address.Line1=draft.Line1;address.City=draft.City;address.PostalCode=draft.PostalCode;address.Country=draft.Country;
        address.StateCode=draft.StateCode;address.StateName=draft.StateName;address.IsDefaultBilling=draft.IsDefaultBilling;
        address.IsDefaultShipping=draft.IsDefaultShipping;
    }

    private static IReadOnlyList<ImportAcceptedField> FieldBaselines(ImportMappingKey identity,LegacyCustomerMasterCandidate source,MasterWrite write)
    {
        var result=new List<ImportAcceptedField>();
        void Add(string field,string? incoming,string? outgoing,Guid? address=null,Guid? contact=null)
        {
            var key=CustomerImportFieldEvidence.Key(field,address??contact);
            result.Add(new(field,CustomerImportFieldEvidence.RuleVersion,address,contact,
                CustomerImportFieldEvidence.Fingerprint(identity,key,incoming),CustomerImportFieldEvidence.Fingerprint(identity,key,outgoing)));
        }
        Add("Legal name",source.LegalName,write.Customer.LegalName);
        Add("GSTIN",source.Gstin.Value,write.Customer.Gstin);
        Add("PAN",source.Pan.Value,write.Customer.Pan);
        Add("Mobile",source.Mobile.Value,write.Customer.Mobile);
        if(write.Billing is { } billing)
        {
            Add("Billing address line",source.BillingAddress,billing.Line1,billing.Id);
            Add("Billing city",source.City.City,billing.City,billing.Id);
            Add("Billing PIN",source.City.PossiblePin,billing.PostalCode,billing.Id);
            Add("Billing state",source.StateCode,billing.StateCode,billing.Id);
        }
        if(write.Contact is { } contact)
            Add("Contact alternate telephone",source.Phone.Value,contact.AlternatePhone,contact:contact.Id);
        return result;
    }

    private static bool SameBaselines(IReadOnlyDictionary<string,ImportAcceptedField> current,IReadOnlyList<ImportAcceptedField> next)=>
        current.Count==next.Count && next.All(f=>current.TryGetValue(CustomerImportFieldEvidence.Key(f.FieldKey,f.AddressId??f.ContactId),
            out var saved) && saved==f);
}
