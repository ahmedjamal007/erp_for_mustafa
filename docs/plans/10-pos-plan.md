# Plan: POS (build step 5) with the minimal Treasury it needs

Status: **approved** (2026-12-16, with the §9 proposals S1–S7) · **built, awaiting the client's test** (2026-12-16). See §11 for what was built and the decisions taken while building.

This step builds the **core POS** (R4, with the cheque fields of R7/R7b) and only the parts of **Treasury** that POS payments need.
It replaces the build order of plan 02 §1 (Treasury before POS), by the client's choice O1 below. Plans 02 and 04 keep the full design;
this plan says what is built now and fixes the open points.

## 1. Answers

Earlier (plan 02): **P1** the unpaid remainder becomes customer debt, no credit limit · **P4** USD payments are converted to SDG at the
invoice rate · **P13** one company per database · **P5/K1/K3** (plan 04): a cheque counts toward the invoice's Total Paid but not toward
the customer's balance until cleared; Pending → Cleared / Bounced · **R7b**: each cheque has a deposit bank account (active accounts,
default the most recently added).

Received 2026-12-16:

| # | Answer |
|---|---|
| O1 | **POS now, with a minimal Treasury**: one cash box, company bank accounts, banks list, cheques recorded as Pending. Debt payments, clearing / bouncing cheques, transfers and bank reports come in the Treasury step after POS. |
| P2 | **Overpayment = change**: only the invoice total is recorded as paid; the screen shows the change to give back in cash. |
| P7 | **Discount by permission with a maximum % per role** (e.g. cashier 5 %, manager unlimited). The price comes from the product; changing it on the invoice needs its own permission. |
| P7b | **Below cost: allowed with a warning** naming the item; the profit report will show the loss. |
| P11 | Invoice number **INV-2026-000001**, restarting at 1 every year. |
| P11b | **No back-dating**: the invoice date is the moment of confirmation. |
| P9 | **SDG with 2 decimals**; USD 2 decimals; amount in Arabic words **with piastres** (قرش) when there are any. |
| P8 | **Bonus entered freely** by users with the bonus permission; it is taken from stock; its cost counts in profit. |
| C8 | A ready-made customer **عميل نقدي (Cash customer)** for walk-in sales; its invoices must be **fully paid** (no debt on an unknown buyer). |
| P10 | **Rate fixed at confirmation**; the draft shows the current rate live. |
| P14 | **Drafts: creator only** (administrators see all); kept until confirmed or deleted by hand. |
| P3/P6 | **Returns right after the core POS** is tested (next part, with manager approval). |
| P12 | **QuestPDF** (Community licence: the client is under USD 1M revenue). |
| B1 | **Batch pre-selected: earliest expiry not yet expired**; the cashier can change it. If one batch is not enough, the line is split across batches (next earliest). Expired batch: warning only (I9c). |
| K10 | **Post-dated cheques allowed**; recorded as Pending. |

## 2. Minimal Treasury (built now)

| Table | Columns |
|---|---|
| `cash_boxes` | one row created at start-up, **الخزينة الرئيسية**; balance_sdg (cached, changed only with a movement) |
| `bank_accounts` (R2) | bank name, account holder, account number, branch, **currency** (SDG / USD), opening balance, **current balance** (cached), active, notes |
| `banks` | the list of **cheque-issuing banks** (customer's bank): name_ar, name_en, active |
| `treasury_movements` | append-only: cash box **or** bank account, date, direction (in / out), amount, currency, source document (type + id + number), description, user. One row per document per account; balance changed only together with a row, under a row lock |
| `incoming_cheques` | plan 04 §2: bank, cheque no., transaction no., currency, amount, rate, SDG / USD, cheque date, customer, invoice + payment, deposit bank account, status **Pending**, notes. **UNIQUE (bank, cheque no.)** (R7) |

Screens (left menu **Treasury / الخزينة**): cash box balance and its movements; bank accounts (list, add / edit, deactivate, balance and
movements); banks list (add / edit / deactivate); incoming cheques list (search by cheque no., transaction no., bank, customer, invoice;
filter by status, bank, cheque date; open the invoice). Opening balance of a bank account = a movement "Opening balance" (audited).

Not now (Treasury step after POS): debt payments + receipt, clear / bounce cheques, cheque date alerts, deposits / withdrawals /
transfers between accounts, bank statements and reports, cash closing.

## 3. POS: data (plan 02 §3, updated)

- `pos_drafts`, `pos_draft_lines`, `pos_draft_payments`: stored on the server, **auto-saved** about 1 s after a change; no stock, money
  or debt effect. A draft line holds product, batch, quantity, bonus, unit price.
- `sales_invoices`: **invoice_no** `INV-yyyy-000001` (unique), draft_id (unique, makes Confirm run once), confirmed_at (UTC), customer,
  cashier, exchange_rate, subtotal, discount type / value / SDG, net SDG / USD, paid SDG / USD, remaining SDG / USD, **change given SDG**,
  amount in words, notes.
- `sales_invoice_lines`: product (name snapshot), **batch** (batch no. + expiry snapshot), quantity, bonus, unit price, line total,
  **unit cost** of the batch (profit).
- `sales_invoice_payments`: method (Cash / BankTransfer / Cheque), currency, amount, rate, SDG / USD, reference / transaction no.,
  bank account (transfer) or incoming cheque, notes.

## 4. Calculations

```
line_total    = quantity × unit_price                       (SDG, 2 decimals; bonus is free)
subtotal      = Σ line_total
discount      = fixed SDG  |  subtotal × % ÷ 100            (≤ role maximum %, see P7)
net_sdg       = subtotal − discount ;   net_usd = round(net_sdg ÷ rate, 2)
payment_sdg   = amount (SDG)  |  round(amount × rate, 2) (USD)
paid_sdg      = Σ payment_sdg
change_sdg    = max(0, paid_sdg − net_sdg)                  (only from cash; see §9 S2)
remaining_sdg = max(0, net_sdg − paid_sdg)                  → customer debt (P1); must be 0 for the cash customer
```

Amount in words: `IAmountInWords` (Arabic): «فقط مائة ألف وخمسمائة جنيه سوداني وخمسة وعشرون قرش لا غير», tested on a table of amounts.

## 5. Confirmation (one transaction, exactly once)

1. Lock the draft; already confirmed → return that invoice.
2. Validate: customer active; lines (product active, quantity > 0, batch belongs to the product); discount ≤ role maximum; price changes
   only with the permission; payments (required fields, active bank account, cheque bank active, cheque not duplicated); a current rate exists;
   cash customer fully paid.
3. Lock the batches (id order) and require quantity + bonus ≤ batch quantity; otherwise roll back with a message naming product, batch
   and available quantity. A second invoice for the same batch waits and is checked again.
4. Lock this year's invoice sequence, take the next number.
5. Write: invoice, lines, payments; **stock** (sale movements through the Inventory service); **treasury** (cash in = cash received −
   change; transfer into the bank account); **incoming cheques** (Pending); **customer ledger** (debit net; credit for cash and transfer
   payments; nothing for cheques); audit.
6. Mark the draft confirmed → commit. Any failure → nothing is saved; the draft is unchanged.

## 6. Screens

- **Sales / المبيعات** (left menu): POS tabs, one draft per tab, reopened at start-up.
  - Customer: the same autocomplete as the customer statement (name / phone / code), showing balance and the **red overdue badge**.
  - Product: barcode scan adds at once; search by name or code; batch list with expiry state; the earliest-expiry batch is pre-selected (B1).
  - Lines grid: product, batch / expiry, quantity, bonus, price, total; keyboard flow (Enter to the next cell).
  - Totals: subtotal, discount (amount / %), net SDG and USD, today's rate, amount in words.
  - Payments: add Cash (SDG / USD), Bank transfer (account, transaction no.), Cheque (bank, cheque no., transaction no., amount,
    currency, cheque date, deposit account, notes); totals per method; paid, remaining, **change** (in green when cash exceeds the total).
  - Warnings before confirming: below-cost items (P7b), expired batches (I9c), overdue customer (plan 09 §8).
  - **Confirm**, then **print preview / print / save PDF** (A4).
- **Sales invoices** tab: search by number, customer, date; open the read-only invoice; reprint (marked **نسخة**).
- **Customer statement**: the **Open** button on an invoice row shows the invoice pop-up (R14, first part).

## 7. Printing (A4)

QuestPDF, Arabic right-to-left. `InvoicePrintModel` (data) is built by the API; a template renders it. Content: company header (logo,
name, all phones, locations, additional info), invoice no. / date / cashier, customer (code, name, phone), lines (product, batch / expiry,
quantity, bonus, price, total), subtotal, discount, net SDG and USD, rate, amount in words, payments summary (method, amounts, cheque
details), paid, remaining, previous and new customer balance, signature lines. A plain, temporary layout until the client's design arrives.

## 8. Permissions and roles

`sales.pos` (create and confirm invoices), `sales.discount` (with the role's **maximum discount %**, a new field on roles in
Administration → Roles), `sales.change-price`, `sales.bonus`, `sales.invoices.view-all` (otherwise own invoices only), `sales.reprint`,
`treasury.view`, `treasury.manage` (bank accounts, cash box view), `banks.manage`, `cheques.view`.
Ready-made roles: **Cashier**: pos, bonus, discount up to 5 %; **Manager**: all, discount 100 %; **Accountant**: view-all, reprint,
treasury.view, cheques.view; Storekeeper: none.

## 9. My proposals (confirm or correct)

| # | Proposal |
|---|---|
| S1 | A **bank transfer** goes into one company bank account **in the account's currency**: a USD account receives USD transfers, an SDG account SDG transfers. |
| S2 | **Change** is given in SDG cash and only when the payments include cash: change ≤ cash received. Overpaying by cheque or transfer is refused. |
| S3 | A **USD cheque** keeps its USD amount and the invoice rate (its SDG value counts toward Total Paid); the deposit account currency question (plan 04 K11) is settled in the Treasury step. |
| S4 | The cash customer may pay by cash, transfer or cheque, but the remaining amount must be 0. |
| S5 | Prices on a draft follow the product's current price until confirmation (a price change by the manager reaches open drafts). |
| S6 | **Videos (R3)**: after you test the POS, I make the explainer videos 01–08 and 10 (`videos/`, Remotion) before the step counts as done; 09 (returns) comes with returns. |
| S7 | Order of the work: Treasury basics → POS drafts and screen → confirmation → printing → invoices list and pop-up → tests → videos. |

## 10. Tests (main cases)

Calculations and rounding (2 decimals, % discount, USD conversion, change); amount in words table; discount above the role maximum
refused; price change without permission refused; confirmation once (double click / retry returns the same invoice); stock never below
zero with two cashiers selling the last pieces of a batch at the same time (MySQL); batch split; numbering gap-free and restarting in a
new year; cash customer must be fully paid; duplicate cheque (bank + no.) refused, also when two invoices race (MySQL); ledger rows
(invoice debit, cash / transfer credits, nothing for cheques) and cached balances = Σ movements for customers, cash box and bank accounts.

## 11. Built (2026-12-16)

- **Server:** `SalesService` (options, product / batch search, drafts with server-side totals, allocation and warnings, confirmation,
  invoices, printing), `TreasuryLedger` (the only place where cash box / bank balances change) and `TreasuryService` (cash box,
  bank accounts, banks, incoming cheques). Migration `AddPosAndTreasury` grants the §8 permissions and discount limits to the
  ready-made roles (Cashier 5 %, Manager 100 %). At start-up the main cash box and the built-in customer **عميل نقدي** (C000000) are created;
  the cash customer cannot be deleted or deactivated. Sold products cannot be deleted from Inventory.
- **Desktop:** **Sales** page (POS tabs, one per open draft, autosaved about a second after typing stops; Sales invoices tab;
  invoice window with preview / print / save PDF) and **Treasury** page (cash box, bank accounts, banks, incoming cheques).
  The customer statement's **Open** button now shows the invoice window. Keys: F4 customer, F2 product / barcode, F9 confirm.
  The maximum discount % is set per role in Administration → Roles.
- **Decisions while building** (small, reversible):
  - The cashier's customer search has its own endpoint guarded by `sales.pos`, because the Cashier role has no `customers.statement`.
  - The print **preview is not counted**; a real print or a saved PDF is. From the second one on the invoice is marked **نسخة** and
    needs `sales.reprint`.
  - Draft warnings carry a code, so the cashier sees them in Arabic or English.
  - The PDF uses the Windows font **Tahoma** (Arabic), read from the Windows fonts folder, so every PC prints the same.
  - Invoice line totals use the line quantity only (bonus pieces are free); the below-cost warning counts the bonus pieces’ cost.
- **Tests:** calculations and amount-in-words table, confirmation (stock, ledger, cash box, bank), change, double confirmation,
  batch order / split / chosen batch, stock never negative, role discount limit, price / bonus permissions, below cost, yearly
  numbering, cash customer, cheques (pending, no credit, duplicates), transfer currency, excess non-cash, balances = Σ movements,
  draft / invoice visibility, reprint rule, purge refusal, bank opening balance lock, PDF rendering; on MySQL: two cashiers selling
  the last pieces, triple confirmation of one draft, two invoices with the same cheque, eight cashiers at once (numbers gap-free).
- **Real-time stock** (client request 2026-12-16): when a receipt, adjustment, opening import or sale that moved stock is committed,
  the API sends "stock-changed" with the product ids over the notifications hub. Open POS invoices containing those products
  re-check at once (available quantity, batches, shortage warnings), and an open product list refreshes. Unsaved typing is
  never overwritten.
- **Next after the client's test:** feature videos (S6), returns, then R14 (statement PDF / Excel with invoice details).
