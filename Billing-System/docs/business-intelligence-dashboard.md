# Business Intelligence Dashboard

## Entry points and authorization

After sign-in, **Dashboard** opens Business Dashboard when the active company grants **Business Dashboard → View**. Other users retain the configured landing page fallback. Dashboard company selection applies only to this read-only workspace. Operational links require the active company and the destination's existing permission. Sales links carry the analysis dates into the Sales Invoice list. Links to Ledger modules open the appropriate tab.

The service rechecks the authenticated session, active company membership and module capability inside each read-only SQLite snapshot. Sales analytics require **Sales Invoice → View** and **View Financials**. Receivables and collections require **Customer Ledger → View** and **View Financials**. Cheque details require **Customer Cheque → View**. Mobile numbers require **Customer → View**. Backup status and creation use the existing installation-scoped backup service. Reports require **Business Dashboard → Export** and the same data permissions as the screen. Editing company thresholds requires **Business Dashboard → Settings** through the existing Settings permission and audit workflow. No permissions were granted automatically.

## Measures

| Area | Basis |
| --- | --- |
| Sales | Taxable sales after invoice discounts, with gross billed amounts separately identified. Only issued, noncanceled invoices with matching invoice ledger recognition are included. Drafts, canceled invoices and unrecognized legacy invoices stay outside operational sales. |
| Products | Frozen invoice-line quantities and taxable values. Quantity rankings are grouped by billed unit. Average realized rates stay within that unit. Missing or unreadable snapshots are called out and prevent a definitive product inactivity list. |
| Buyers | Recognized taxable purchase value, gross billing, invoice count and comparison period. Payment and authoritative ledger information appear only where evidence and permissions support them. |
| Upcoming and overdue cheques | Existing incoming cheque instruments with no effective lifecycle event. The cheque date drives deposit reminders. The default window includes today through three days from today. Dates earlier than today are overdue deposit reminders. Overlapping categories are shown separately. |
| Receivables and ageing | Existing authoritative outstanding projection across all origin years, with known subtotals and separate unknown due dates. This remains on the business date when the sales analysis period changes. |
| Payment follow-up | Positive authoritative customer ledger balance above the company threshold, with no qualifying effective payment at or after the calendar-month cutoff. Full reversals and returns reduce recognized payments to zero. For a customer who has never paid, the oldest reliably outstanding invoice is used when available. Incomplete payment history suppresses follow-up calculations. |
| Collections | Valid recognized cash, electronic payments and cleared cheques. Net totals subtract effective receipt reversals and cheque returns. The selected-period receipts-to-gross-billing ratio is a period cash indicator. Per-mode retained funds use the original recognition date and subsequent reversals through the business date. |
| Product inactivity | Active products old enough to have completed the configured lookback with no recognized sales in that window. Never-sold items are shown separately through their last-sale label. |
| Recommendations | Deterministic rules based on pending cheques, inactivity-qualified balances, observed demand, customer concentration, comparable month-to-date sales and backup health indicators. Dashboard shortcuts use existing operational screens. |

## Settings

Open **Settings → Dashboard Settings** under the current company scope. The existing Settings editor supports saving, canceling and restoring the section's defaults. Defaults are three calendar months for payments, zero rupees with a strictly positive balance required, three upcoming cheque days, 90 days for product and buyer inactivity, ten follow-up rows, top ten products and buyers, current financial year, five-minute refresh, 25% single-customer and 60% top-five concentration thresholds. Sales, follow-up and cheque sections can be disabled. Numeric ranges are validated. Refreshes cancel superseded requests and clear data on company or access changes.

## Coverage and limitations

- The installed cheque model exposes Pending and recorded lifecycle events. Deposit date, separate expected clearance date and responsible operator are unavailable for the pending instruments shown.
- Customer payment inactivity omits opening-only or adjustment-only positions with no reliable outstanding invoice basis. Insufficient dates are treated conservatively. Authoritative amounts stay unavailable for affected legacy histories.
- Historical non-posting archive analytics, linked sales-credit/return analytics, historical cost and inventory recommendations are unavailable in this implementation. The dashboard does not infer stock or profitability from current product rates.
- The main screen renders a completed authorized projection after asynchronous refresh. It does not progressively render individual query results. The sales snapshot query streams invoices while building bounded on-screen rankings. The outstanding and receipt projections still inspect company-wide history for completeness.
- Navigation passes sales dates and the selected buyer, opens specific customer and product records, and carries selected cheque and receipt references into Cheque Management. Pending refund and adjustment approvals are counted for users with the applicable permissions. A separate allocation-based invoice collection percentage remains incomplete.
- Exports use an authorized fresh projection and include company, dates, thresholds and completeness labels. Cheque export follows the selected alert category and rejects results over 10,000 pending rows. XLSX retains identifiers as text. CSV applications may require importing identifier columns as text for leading zeros. Rankings follow configured limits. Inactive products are limited to 1,000 rows.
- Backup status reflects the existing service. Dashboard backup creation starts the existing authorized manual backup workflow. Dashboard loading and refresh use read-only storage.

## Operational evidence

Read-only inspection on 6 December 2026 found two recognized, noncanceled GRAFTEX INDIA invoices with ₹2,413.71 in gross recorded debits and zero pending incoming cheques. These are independently read source figures, not a live WPF rendering. The installation `76377c3a-9fd7-476a-ab20-1e5af109f89b` remains Ready with 33 migrations through `20261201000100_CustomerImportHistory`. SQLite integrity was `ok`, foreign-key violations were zero, and all 93 table fingerprints matched across the comparison.

The reviewed builds are under `.local/business-intelligence-dashboard`. No standard executable was overwritten, and the application was not started for inspection. No migration, tests, financial mutations, permission grants, Git commits or Windows provisioning occurred. Live dashboard behavior remains unverified.

## Changed files

- `src/GTS.Billing.Application/BusinessDashboard.cs`
- `src/GTS.Billing.Application/PermissionCatalog.cs`
- `src/GTS.Billing.Application/SettingsRegistry.cs`
- `src/GTS.Billing.Infrastructure/BusinessDashboardService.cs`
- `src/GTS.Billing.Presentation.Wpf/BusinessDashboardView.cs`
- `src/GTS.Billing.Presentation.Wpf/CatalogViewModel.cs`
- `src/GTS.Billing.Presentation.Wpf/CustomerLedgerView.xaml.cs`
- `src/GTS.Billing.Presentation.Wpf/CustomerViewModel.cs`
- `src/GTS.Billing.Presentation.Wpf/App.xaml.cs`
- `src/GTS.Billing.Presentation.Wpf/MainWindow.xaml`
- `src/GTS.Billing.Presentation.Wpf/MainWindow.xaml.cs`
- `src/GTS.Billing.Presentation.Wpf/SettingsViewModel.cs`
