# Plan: Customer balances, debt payments, accounts tree, account statement (R8) + Bank cheques / Incoming cheques (R7, revised)

Status: **proposal, awaiting answers (§10)**. No code written.

## 0. Starting point (review result)

The requirements refer to an *existing* Customers list, invoices, payments, returns, incoming cheques, Notifications and bank accounts.
**None of these exist yet.** Only the foundation (users, roles, audit, backup scripts) is built, and plan 03 (company profile +
exchange rates) is awaiting approval. So this plan defines **how those modules must record their data** so that the balance,
tree and statement are correct from day one, instead of being added afterwards.

Agreed build order (D1), with where each part of this plan lands:

| Step | Module | Parts of this plan built there |
|---|---|---|
| 1 | Settings (company profile) + Exchange rates | shop header and rates used by receipts and statements |
| 2 | Backup | none |
| 3 | Products & Inventory | none |
| 4 | **Customers** | customers, **customer ledger + cached balance**, tree (customer level), account statement + printing |
| 5 | **Treasury** | cash box, company bank accounts (R2), **banks list, incoming cheques, clear/bounce, Notifications**, **debt payments + receipt** |
| 6 | **POS** | invoices, invoice payments, cheque payment fields, returns; they post to the ledger; tree levels 2–3 fill in |

## 1. Balance model: one customer ledger

Every transaction that changes a customer's balance writes **one row** to an append-only ledger, in the **same database
transaction** as the document that causes it.

`customer_ledger_entries`

| Column | Notes |
|---|---|
| id, customer_id | |
| entry_type | `Invoice`, `InvoicePayment`, `DebtPayment`, `ChequeCleared`, `Return` |
| source_id, document_no | the invoice / payment / cheque / return it comes from |
| entry_date | business date-time (UTC) used for ordering and the statement period |
| debit_sdg, credit_sdg, debit_usd, credit_usd | `decimal(18,4)`; exactly one side is non-zero |
| exchange_rate | the rate used for the USD value |
| description | e.g. "Invoice INV-…", "Cheque 123456, Bank of Khartoum, cleared" |
| created_by, created_at | |

- `UNIQUE (entry_type, source_id)`: a document can post **only once** (double clicks and retries do nothing twice).
- Rows are never updated or deleted, and there is no API to write one directly. So **balances cannot be edited manually**.
- `customers.balance_sdg` and `customers.balance_usd` keep the running total, so the tree can sort/filter thousands of customers
  instantly. They are changed **only** in the same transaction as a ledger row, after `SELECT … FOR UPDATE` on the customer row.
  A test (and an administrator "verify balances" check) confirms *cached balance = Σ ledger* for every customer.
- **Balance = Σ debit − Σ credit.** The statement reads the same rows, so **balance and statement always match**.

What posts to the ledger:

| Event | Ledger row | Amounts |
|---|---|---|
| Invoice confirmed | **Debit** | net total after discount; USD = net ÷ invoice rate |
| Cash / bank-transfer payment on the invoice | **Credit** (same transaction as the confirmation) | stored payment SDG/USD |
| Cheque payment on the invoice | **none** (incoming cheque *Pending*) | |
| Debt payment, cash / bank transfer | **Credit** | stored SDG/USD |
| Debt payment, cheque | **none** (incoming cheque *Pending*) | |
| Cheque marked **Cleared** | **Credit**, dated on the clearing date | see Q2 |
| Cheque marked **Bounced** | **none** | |
| Return confirmed | **Credit** | return value; see Q3 |
| Draft invoice, anything unconfirmed | **none** | |

Why a ledger instead of adding up invoices/payments/cheques/returns on every screen: the tree stays fast, the running balance
on the statement is a simple ordered read, and each amount is frozen with its own rate (R8 §1.3).

## 2. Incoming cheques (R7 revised) and the banks list

`banks`: the list of **cheque-issuing banks** (customer's bank). id, name_ar, name_en, is_active. Users with `banks.manage` add banks.
This is different from the company's own **bank accounts** (R2, Treasury).

`incoming_cheques`

| Column | Notes |
|---|---|
| id, bank_id, cheque_no, transaction_no | all required |
| currency, amount_original, exchange_rate, amount_sdg, amount_usd | stored in both currencies |
| cheque_date | required |
| customer_id | |
| source | **either** `sales_invoice_id` + `sales_invoice_payment_id` **or** `debt_payment_id` (database check: exactly one) |
| received_at, recorded_by_user_id | |
| status | `Pending` → `Cleared` or `Bounced` (final) |
| deposit_bank_account_id | company bank account that receives the money (R7b §2.2); chosen while Pending or at clearing; **required to clear** |
| cleared_date, cleared_by, ledger entry link, treasury transaction link | |
| bounced_date, bounce_reason, bounced_by | |
| notes, version | `AuditableEntity` → full audit of creation and every change |

- **Duplicate rule:** `UNIQUE (bank_id, cheque_no)` (cheque no. trimmed); see K9. Checked early while typing (clear message,
  naming the existing cheque's customer and document) and **enforced by the database** at confirmation.
- **Created only** in the invoice-confirmation transaction or the debt-payment transaction, so never from a draft, and only once.
- **Pending:** no ledger row, no bank balance change. It still **counts toward the invoice's Total Paid** (R7 §1).
- **Deposit bank account** (client answer, R7b): each cheque has a *Bank Account* dropdown listing only **registered, active** company
  bank accounts (Treasury, R2). Default = **the most recently added active account**; the user can change it per cheque. Clearing is refused
  without one.
- **Clear** (`cheques.clear`): clearing date + deposit account → one transaction: lock the cheque row, require `Pending`, lock the bank account row,
  set `Cleared`, write the ledger **credit**, update the customer balance, **add the amount to the bank account balance** (a treasury deposit
  transaction), save the account on the cheque. Runs only once per cheque.
- The list shows the deposit bank account for cleared cheques.
- **Bounce** (`cheques.bounce`): bounce date + reason, require `Pending`; no balance change. It stays visible in the tree and statement.
- **Notifications → Incoming Cheques:** newest first; search cheque no., transaction no., bank, customer, invoice/payment no.;
  filter status, bank, cheque date; open the invoice (or the debt payment). Notifications is designed as a general module with categories (K5).

## 3. Debt payments (سداد المديونية) and receipt

`customer_debt_payments`: id, **payment_no** (unique, from `document_sequences`), customer_id, payment_date, method
(Cash / Cheque / BankTransfer), currency, amount_original, exchange_rate, amount_sdg, amount_usd, cash_box_id / bank_account_id +
reference_no / incoming_cheque_id, **balance_before / balance_after (SDG, USD)** stored for exact reprints, notes,
received_by_user_id, print_count, `AuditableEntity`.

Saving (`POST /customers/{id}/debt-payments`), one transaction:
1. Lock the customer row; read the balance.
2. Validate: method fields, amount > 0, **amount ≤ allowed maximum** (Q5), cheque not duplicated, rate available.
3. Take the next payment number.
4. Insert the payment. Cash/transfer → ledger credit + balance update + treasury transaction (cash box or bank account).
   Cheque → incoming cheque *Pending*; balance unchanged (receipt shows before = after).
5. Commit, then open the receipt in print preview.

Not allocated to invoices: invoices' own paid/remaining amounts do not change (R8 §2).

**Receipt:** `ReceiptPrintModel` (data) is built by the API; a separate template renders it (A4/A5? see Q15). It contains the shop header
(company profile, plan 03), number/date/time, customer, SDG + USD + rate + Arabic words, method details, *"خاضع لصرف الشيك"* for cheques,
balance before/after, the receiver, and signature lines. Reprints from the tree are marked **نسخة**.

## 4. Customer accounts tree

Lazy-loaded; nothing below a customer is loaded until it is expanded.

| Level | API | Shows |
|---|---|---|
| 1 Customer | `GET /customers/accounts?search&withBalanceOnly&sort&page` | name, code, phone, **balance SDG \| USD**, invoice count. Search by name/phone/code, filter, sort by name/balance, paged |
| 2 Invoices + debt payments | `GET /customers/{id}/accounts/items` | invoices (no., date, net SDG \| USD, paid, remaining, Paid/Partially Paid/Unpaid, highlighted if remaining > 0) and debt payments (no., method, SDG \| USD, date, cheque status, **Reprint receipt**), newest first |
| 3 Invoice movements | `GET /sales/invoices/{id}/movements` | payments (method, amount, date, reference, cheque status) and returns (no., amount, date) |

Double-click an invoice → read-only invoice view (built with POS). Desktop: virtualized `TreeView`, debounced search.

## 5. Account statement (كشف حساب)

`GET /customers/{id}/statement?from&to` returns `StatementPrintModel`:
- **Opening balance** = Σ ledger before `from` (zero when there is no earlier entry).
- Lines = ledger entries in the period, ordered by entry date then id: Date, Type, Document No., Description, Debit, Credit, running Balance SDG, Balance USD.
- Totals of debit and credit; **closing balance** SDG, USD and in Arabic words (the `IAmountInWords` service from the POS plan).
- Note under the table: **pending and bounced cheques** (bank, cheque no., amount, cheque date, status); see Q14.

Printing: A4, Arabic RTL, print preview, Save as PDF, page numbers, table header repeated on every page. Proposed renderer
**QuestPDF** (POS plan P12, licence question still open). Header from the company profile (name, logo, phones, locations, additional data).

## 6. Permissions (new)

`customers.view`, `customers.manage`, `customers.statement`, `customers.debt-payments.create`, `receipts.reprint`,
`cheques.view`, `cheques.clear`, `cheques.bounce`, `banks.manage`. Roles get them in Administration → Roles.

## 7. Audit

All tables above are `AuditableEntity`, so every insert/change writes `audit_logs` (old/new values, user, PC, time) in the same transaction.
Debt payments, cheque creation (with invoice/payment and user) and cheque status changes are therefore audited, and the ledger
itself is a permanent record of every balance change.

## 8. Tests (main cases)

Ledger: each event posts the correct side and amounts; a duplicate post is rejected; cached balance = Σ ledger after random sequences.
Concurrency: two debt payments for the same customer at once cannot both exceed the balance; clearing a cheque twice at the same time posts once.
Cheques: duplicate bank + cheque no. rejected; Pending → Cleared/Bounced only; drafts never create cheques; a failed confirmation leaves no cheque.
Statement: opening balance at period boundaries, running balance, totals, closing = customer balance when the period is "all dates".
Amount in words: a table of amounts.

## 9. Changes to earlier plans

- POS plan P5 is **answered**: a cheque counts toward the invoice's Total Paid, but **not** toward the customer's balance until cleared.
- POS plan K1 is **answered**: Pending / Cleared / Bounced; Cleared and Bounced are final. K3 is answered: a bounced cheque never reduced the balance, so nothing is reversed.
- POS plan §9 (incoming cheques) is replaced by §2 of this plan.
- POS confirmation (§5 of the POS plan) also writes the ledger rows in §1.

## 10. Questions (answers needed before coding)

**Answered 2026-12-15 (see [plan 09](09-customers-plan.md)):** C1 = one name + mobile; mobile optional, may repeat; **Q1 = USD balance is the
SDG balance ÷ today's rate** (not a historical sum); **Q4 = no opening balances**.

**Balance and USD**
- **Q1 (important): USD balance drift.** Example: invoice 500,000 SDG at rate 5,000 = **100 USD**. Next week the customer pays
  500,000 SDG cash at rate 5,500 = **90.91 USD**. SDG balance = **0**, but USD balance = **9.09 USD**. Is that what you want
  (USD shows the historical value), or should the USD balance be **SDG balance ÷ today's rate** (always 0 when SDG is 0)?
- **Q2:** A cleared cheque's value: the amount fixed when the cheque was received (its SDG and USD), or recalculated at the **clearing date's**
  rate (R8 §1.3 says "the exchange rate of its date")? For a USD cheque this changes the SDG credited.
- **Q3:** Returns always reduce the balance. If the invoice was already fully paid, the balance goes **below zero** (the shop owes the customer).
  Allowed (customer credit used on the next invoice)? Or must the customer be refunded in cash? Return value includes its share of the invoice discount (POS P6)?
- **Q4:** "No opening balances": when a new client starts using the system, their customers already owe money from before (Excel/paper).
  Really no way to enter that? If needed: a one-time **opening balance document** per customer (dated, audited, admin only, shown first on the statement).

**Debt payments**
- **Q5:** The maximum payment is the current balance, but that balance still includes **pending cheques**. If the customer pays the full balance in cash
  and a pending cheque clears later, the balance goes negative. Maximum = balance − pending cheques? And what happens when clearing a cheque would take the balance below zero?
- **Q6:** Can the payment date be in the past? If yes, which rate: the one in effect on that date?
- **Q7:** Receipt number format (e.g. `RCP-2026-000001`), and does it restart each year?
- **Q8:** Which cash box receives cash debt payments (one shop cash box, or per cashier; POS P15)?
- **Q15:** Receipt paper size: A4, A5 or half-A4?

**Tree and invoices**
- **Q10:** A **bounced** cheque on an invoice: does the invoice keep showing it as paid (Total Paid unchanged), or does its remaining amount go back up
  (status returns to Partially Paid / Unpaid)?
- **Q11:** Invoices with a remaining amount stay highlighted as debts even after debt payments have paid off the customer's whole balance
  (debt payments are not allocated to invoices). OK, or only highlight while the customer still has a balance?
- **Q12:** Does a return reduce the invoice's own remaining amount?

**Statement**
- **Q13:** Debit and Credit columns in SDG only (USD only in the balance columns), or both currencies in every column?
- **Q14:** The pending/bounced cheques note: cheques pending **today**, or pending at the statement's **To** date?

**Cheques**
- **K2: answered** (R7b): chosen per cheque from the active company bank accounts, defaulting to the most recently added one.
- **K11:** Bank accounts have a currency (R2). A **USD cheque** cleared into an **SDG account** (or the reverse): converted at which rate
  (the cheque's stored rate or the clearing date's, see Q2)? Or may cheques only be deposited into an account of the same currency?
- **K4 (the requirement asks this explicitly):** Alert when a cheque's date arrives? Where (Notifications badge, sign-in message), for whom, and how many days before?
- **K6:** Who may clear/bounce cheques and add banks (permissions in §6, granted to which roles)?
- **K7:** Cleared and Bounced are final. If a user clicks the wrong one by mistake, can an administrator reverse it (with a reason, audited)?
- **K8:** Bounced cheque: any bounce fee added to the customer's debt?
- **K9:** Cheque numbers are only unique inside one chequebook, so two different customers at the same bank **can** have the same cheque number.
  Keep the rule "bank + cheque no. unique", or make it bank + cheque no. + customer (or + transaction no.)?
- **K10:** Post-dated cheques (cheque date in the future) are common. Allowed? Can a cheque be cleared before its date?
- **K5:** Will Notifications have other categories later (low stock, debts due)? (We design it as a general module either way.)
