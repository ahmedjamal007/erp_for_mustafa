# Plan: Customers (build step 4)

Status: **approved 2026-12-15 (including the proposals in §7); built and tested by the client 2026-12-16**. Nothing posts to the ledger yet: POS, debt payments and cheques will post through `ICustomerLedger`.

Scope of this step: the customer records, search, and the **customer ledger** (balance + account statement) that POS, debt payments and
cheques will post to. The full design of balances, debt payments and cheques is in [plan 04](04-customer-accounts-and-cheques-plan.md);
debt payments and cheques are built with Treasury (step 5), invoices with POS (step 6).

## 1. Answers (2026-12-15)

| # | Answer |
|---|---|
| C1 | **One name** per customer + mobile number ("2 names" meant name and mobile). |
| C2 | The mobile is **optional**, but **unique**: one number belongs to one customer (client, 2026-12-16; first agreed as "may repeat"). Numbers are compared digits only, +249 / 00249 = 0. Customers without a mobile are fine. The import rejects a row whose mobile is repeated in the file or already taken. |
| Q4 | **No opening balances**: every balance starts at zero (as R8 says). |
| Q1 | The **USD balance = SDG balance ÷ today's rate** (0 when the SDG balance is 0). Each document still keeps its own USD value at its own rate. |

## 2. Customer record

| Field | Notes |
|---|---|
| Code | automatic, e.g. `C000123` |
| Name | required, up to 150 characters, searchable |
| Mobile | optional, **unique**, searchable (digits, spaces, +, -) |
| Second phone, address, notes | optional (§7 C3) |
| Active | inactive customers are hidden from POS but kept with their history |
| Balance SDG | cached total of the ledger (see §3); shown in USD at today's rate |

Search finds a customer by **name, mobile or code** as you type (fast for thousands of customers). Saving a customer whose name already exists
shows a warning but is allowed (§7 C4).

## 3. Customer ledger (from plan 04 §1, adjusted to Q1)

- Append-only table `customer_ledger_entries`: customer, entry type (Invoice, InvoicePayment, DebtPayment, ChequeCleared, Return), source
  document id and number, business date, **debit / credit in SDG**, the document's own **USD value and rate** (for the statement), description.
  `UNIQUE (entry type, source id)`: a document posts only once.
- `customers.balance_sdg` = Σ debit − Σ credit, changed only together with a ledger row, inside the document's transaction, with the customer row
  locked (`SELECT … FOR UPDATE`). **USD balance is not stored**: it is calculated as balance ÷ today's rate (Q1).
- No screen or API can write a ledger row or change a balance directly. A check "cached balance = Σ ledger" runs in the tests and is available
  to administrators.
- In this step nothing posts to the ledger yet (POS and Treasury will); the service they will call is built and tested now.

## 4. Screens

- **Customers** page (left menu): search box, list (code, name, mobile, balance SDG, balance USD at today's rate, active), add / edit panel.
  Filter "with a balance only", sorted by balance.
- **Account statement (كشف حساب)** tab of a customer: period (default: all dates), opening balance, every movement with running balance, closing
  balance, SDG and USD; Excel export. The **printed A4 statement** comes with POS, when the print engine is chosen (POS plan P12) — the same
  print model will be used by the desktop and later Slack (plan 05 §5).
- Arabic and English texts.

## 5. API and permissions

API: customers (search, get, create, update), statement (`GET /customers/{id}/statement?from&to`), balance check (admin).
Permissions: `customers.view`, `customers.manage`, `customers.statement`; added to the ready-made roles (§7 C6).

## 6. Tests

Code numbering, validation, search by name / mobile / code, duplicate-name warning, ledger posting once per document, balance = Σ ledger
(also under concurrent postings on MySQL), statement opening / running / closing balances at period boundaries, USD at today's rate.

## 7. My proposals (confirm or correct)

| # | Proposal |
|---|---|
| C3 | Optional fields: second phone, address, notes. |
| C4 | Same name twice: a warning, not a block (two customers can really share a name). |
| C5 | A customer is never deleted once it has any transaction; before that, an administrator can delete it (like products). Otherwise deactivate. |
| C6 | Permissions for the ready-made roles: Manager = all three; Cashier = view + manage (adds customers at the till); Accountant = view + statement; Storekeeper = none. |
| C7 | Customer list import from Excel (name, mobile, address) — **not** balances (Q4). |
| C8 | The "walk-in / cash customer" question (POS P1) is decided with POS. |

## 8. Revision 2026-12-16: two screens + overdue debt alert (R13), approved, built and tested by the client 2026-12-16

The client asked to split the Customers page into two screens and to add an overdue-debt alert.

### 8.1 Screen 1: Customers (العملاء والديون)
- The list of customers and their debts (balance SDG, balance USD at today's rate), search, "with a balance only",
  add / edit customer, delete (admin, no transactions), Excel import, "check balances" (admin). Permission: customers.view.
- **Overdue customers** list: name, phone, overdue amount, days overdue, sorted by days overdue (most first).
- Tabs of the Customers page: Customers · Customer statement · Overdue customers · Import customers.

### 8.2 Customer statement tab (كشف حساب عميل)
- 2026-12-16 (client): first built as its own screen, then moved into the Customers page as a tab named
  "Customer statement / كشف حساب عميل"; the separate menu item was removed.
- A search bar at the top with autocomplete: typing a name or phone number shows matching customers in a dropdown
  (overdue customers get a red badge next to the name).
- Picking a customer shows the table of all their transactions (date, type, document number, debit, credit,
  running balance, USD value and rate), with opening / closing balance and Excel export, as in §4.
- Above the table, for an overdue customer: a clear red warning with the overdue amount and the number of days.
- Each invoice row can be opened to show its full details. **Invoices are created by POS (not built yet)**: the
  row and the "open" action are built now; the details window itself is built with POS.
- Permission: customers.statement.

### 8.3 Overdue rule
- Setting (Settings screen, administrator): **"Debt alert after (N) days"**.
- A customer is overdue when the balance is above zero and the oldest unpaid debt is older than N days.
- Oldest unpaid debt: all of the customer's credits (payments, cleared cheques, returns) are applied to the oldest
  invoices first, only for this calculation (nothing changes in the records). Computed when read, so changing N
  changes every alert at once; screens that are open refresh as soon as the setting is saved.
- Cheques count as paid only when cleared (as the ledger does, plan 04).

### 8.4 Questions (see the conversation, answers recorded here)

| # | Answer (2026-12-16) |
|---|---|
| D1 | **Days shown** = age of the oldest unpaid invoice (days since its date), e.g. "unpaid for 47 days". The overdue list is sorted by it. |
| D2 | **Overdue amount** = only the unpaid part of invoices older than N days; the full balance is shown next to it. |
| D3 | **Default N = 30 days**; the administrator can change it; **0 turns the alert off**. |
| D4 | The **overdue customers list is a tab on the Customers page**; picking a customer opens the Customer statement tab with that customer. |

### 8.5 Design
- Setting: `debt_alert_days` (int, default 30, 0 = off) on the company settings, edited in Settings by whoever
  has the settings permission; saving it broadcasts "settings changed" over the existing SignalR connection, so
  open screens reload their alerts.
- Calculation (FIFO, read-only): with all credits C of a customer applied to the oldest invoices first, the oldest
  unpaid invoice is the first one where the running total of debits exceeds C; overdue amount =
  max(0, Σ debits dated before today − N days − C). Done with ledger totals per customer in the database, so the
  overdue list stays fast with many customers. No new table.
- API: `GET customers/lookup?q=` (autocomplete: code, name, mobile, balance, overdue flag/days),
  `GET customers/overdue` (list), overdue fields added to the statement response.
- Tests: FIFO cases (partial payments, payment covering the oldest invoice exactly, returns, a payment newer
  than the invoices, N = 0 off, N changed), lookup by name and phone, list order.

### 8.6 Deferred to after POS (client, 2026-12-16)
- **PDF export of the customer statement**, showing the **details of each invoice** (its items) inside the statement.
  Built after POS, because invoices and their items come from POS, with the same PDF engine as the printed invoice
  (POS plan P12). The client will test it then.
- **The Excel export too** includes each invoice's details (client, 2026-12-16).
- **Invoice pop-up:** the **Open** button on an invoice row (already in the statement tab) shows a pop-up with the
  invoice details (header, items, discount, payments).
- To ask when this is planned: in Excel, the items as rows under each invoice row, or on a second sheet?
