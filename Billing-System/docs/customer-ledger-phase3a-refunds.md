# Customer Ledger Phase 3A

Advance Refunds uses the existing Customer Ledger customer and financial-year selectors. Operators can load receipt funding, assign sources manually or oldest first, and save or reopen a draft. Draft saving requires an active customer, an open-year date, a reason and funding equal to the requested amount. It creates no reservation, ledger posting, document number, payment or cheque.

The funding query uses effective receipt and cheque-clearance credits for the current company and customer. It subtracts effective linked debits and net allocations in integer paise. Active reservations reduce operational availability, while historical unallocated advance remains dated. The refund editor caps each source at the lesser of its dated and current capacity. Earlier-year credits can fund an open-year refund. Future disbursement and reversal stages must extend the linked-debit calculation while retaining effective-date semantics.

Migration `20261125000100_CustomerAdvanceRefundFoundation` follows `20261124000800_ReceiptDocumentIdentity`. It adds refund drafts, funding selections, immutable reservation events, a permission-catalog module and guards on existing allocation and ledger inserts. No ledger tables are rebuilt. Restrictive foreign keys retain source identity. Reservation triggers enforce amount, capacity, scope and release limits. The internal transition requires an existing transaction and an authorized lifecycle caller. It validates exact event IDs for retries and writes state, reservation events and audit together.

Draft view, draft management and reservation visibility have separate permissions. Historical receipt summaries retain dated unallocated advance. Today’s summary can also show operational availability. Invoice cancellation still releases allocations.

Phase 3B must authorize and expose submission and release as a complete lifecycle. Phase 3A exposes no reservation command. Official numbering, approval decisions, disbursement, outgoing cheque handling, refund reversals and debit or credit adjustments are deferred. The migration is prepared only and remains outside the reviewed installed-upgrade list.
