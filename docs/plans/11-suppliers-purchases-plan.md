# Plan: Suppliers & purchases (build step 6)

Status: **approved** (2026-12-16, "approved build 11a", with the §10 proposals P1–P16) · **step 11a built, awaiting the client's test**
(2026-12-17): suppliers, purchase invoices, supplier payments and our cheques, statement, due reminders, and §5b (customer debt payment,
customers' cheque clear / bounce). **Step 11b** (purchase orders with approval and partial deliveries, purchase returns) comes after.
See §12 for what was built. Requirements: R16, R17 in [REQUIREMENTS-LOG.md](../REQUIREMENTS-LOG.md).

## 1. Answers (2026-12-16)

| # | Question | Answer |
|---|---|---|
| A1 | Currency | A purchase invoice is in **SDG or USD**. The supplier balance (what we owe) is kept in **SDG + USD at each document's rate**, like customers. |
| A2 | Posting | A purchase invoice **posts at once when saved**: stock in (batch, expiry, cost) and the supplier balance goes up. |
| A3 | Paying suppliers | **Cash box**, **bank transfer**, **our own cheques**, or **on credit** (paid later against the balance). |
| A4 | Stock receipts | **Kept** for stock that has no supplier (gifts, samples, transfers). Purchase invoices are stock **from a supplier**. |
| A5 | Corrections | A saved invoice can be **edited or cancelled while none of its stock has been sold or moved**; after that, only a **purchase return**. |
| A6 | Supplier bonus | Free pieces have **cost 0** (the paid pieces keep the invoice price). |
| A7 | Selling price | Each line shows the product's current selling price and margin; the user **may type a new selling price**, which updates the product. |
| A8 | Our cheques | Given to the supplier as **Pending** (the supplier balance goes down at once); the **bank balance goes down when the cheque clears**; a **bounced** cheque puts the debt back. |
| A9 | Extra costs | Transport, customs and so on are a **separate expense** (Expenses module, later). Product cost = the supplier's price only. |
| A10 | Opening balances | **None**: suppliers start from zero. |
| A11 | Also needed | **Supplier statement (كشف حساب مورد) PDF + Excel**, **attached scan/PDF** of the supplier's invoice, **due dates with reminders**, **purchase orders**. |
| A12 | Purchase orders | **Partial deliveries**: each delivery is its own purchase invoice; the order stays open until fully received or closed by hand. |
| A13 | Order approval | A **manager approves** an order before it is sent, with a notification (like stock adjustments). |
| A14 | Payment allocation | When paying, the user **chooses which invoice(s)** the payment settles; any amount left over goes to the oldest unpaid invoices. |
| A15 | Attachments | Stored **in the database** (so they are in the daily backup), at most **10 MB** per file. |
| A16 | Pay outstanding balances | Added 2026-12-16: **"Pay outstanding balances"** for **suppliers** (what we owe) **and customers' debts** (سداد المديونية, what customers owe us). See §5b. |

## 2. Documents and their effects

| Document | Number | Stock | Supplier balance | Money |
|---|---|---|---|---|
| Purchase order | `PO-2026-000001` | – | – | – |
| Purchase invoice | `PUR-2026-000001` (+ the supplier's own invoice no.) | **+** (`Purchase` movement) | **+ total** | the part paid at once (cash / transfer / our cheque) |
| Supplier payment | `SPAY-2026-000001` | – | **−** | cash box − / bank − / our cheque Pending |
| Our cheque cleared | – | – | – | bank − |
| Our cheque bounced | – | – | **+** (debt back) | – |
| Purchase return | `PRT-2026-000001` | **−** (`PurchaseReturn` movement) | **−** | – (or a refund, §10 P9) |

Numbering restarts every year, like sales invoices. Every document that moves stock or money runs in **one transaction with row locks**
(products, batches, supplier, cash box / bank account, number sequence), exactly as the POS does, and is safe against double clicks
(a request id, like stock receipts).

## 3. Data (new tables)

| Table | Main columns | Notes |
|---|---|---|
| `suppliers` | code (`S000001`), name (unique), phone (unique when given), contact person, address, default currency, payment terms (days), notes, active, **balance_sdg**, **balance_usd** (cached, = Σ ledger) | AuditableEntity + soft delete; never deleted once used |
| `supplier_ledger_entries` | supplier, type (Invoice, Payment, ChequeBounced, Return, Cancelled), source id, document no., date, debit/credit SDG, USD amount, rate, description | append-only; statement and balance come from here |
| `purchase_orders` / `_lines` | supplier, status (Draft, PendingApproval, Approved, Rejected, PartiallyReceived, Received, Closed), currency, expected date, notes, decided by/at; lines: product, ordered qty, **received qty**, expected unit price | no stock, no money |
| `purchase_invoices` / `_lines` | supplier, our no., supplier invoice no. (unique per supplier), invoice date, **due date**, currency, rate, subtotal, discount, total, **paid** (in the invoice currency), status (Posted, Cancelled), order id (optional), request id; lines: product, batch no., expiry, qty, **bonus qty**, unit price, line total, batch id | |
| `purchase_attachments` | invoice, file name, content type, size, content (LONGBLOB) | PDF / JPG / PNG, ≤ 10 MB each, several per invoice |
| `supplier_payments` / `_payment_parts` / `_allocations` | supplier, number, date, notes, request id; parts: method (Cash, Transfer, Cheque), currency, amount, account, bank, cheque no., cheque date; allocations: payment → invoice, amount in the invoice currency | |
| `outgoing_cheques` | payment part, our bank account, cheque no. (unique per account), amount, currency, cheque date, status (Pending, Cleared, Bounced), decided by/at | the treasury side of A8 |
| `purchase_returns` / `_lines` | supplier, invoice, number, date, reason; lines: invoice line, batch, qty, unit cost | |

Existing tables reused: `stock_batches` / `stock_movements` (types `Purchase` and `PurchaseReturn` already exist), `treasury_movements`
(new types: SupplierCash, SupplierTransfer, OutgoingChequeCleared), `notifications` (new types: PurchaseOrderPendingApproval,
PurchaseOrderDecided, SupplierInvoiceDue), `number_sequences`.

## 4. Purchase invoice rules

- **Lines**: product, batch no. (optional, like receipts), expiry (required when the product has an expiry date), quantity, bonus
  quantity, unit price. A line goes into the batch with the same product + batch no. + expiry, or a new batch, as stock receipts do.
- **Cost (A6)**: paid pieces at the unit price; bonus pieces at **cost 0**. Both are stock movements with their own unit cost.
- **Selling price (A7)**: each line shows the current selling price and the margin at the new cost. A new selling price typed on the line
  updates the product when the invoice is saved (price history keeps the old one). Only users who may manage products can change it.
- **Paid at once**: the invoice form has the same payment rows as the POS (cash / transfer / our cheque). Whatever is not paid stays
  on credit. Saving creates the invoice **and** a supplier payment allocated to it, in one transaction.
- **USD**: a USD invoice keeps its USD amounts and the rate of its date; the ledger stores SDG at that rate and the USD amount, like
  customers. Product costs are stored in SDG (cost = USD price × rate), as Inventory needs.
- **Edit / cancel (A5)**: allowed only while **none of the invoice's pieces has left its batch since** (no sale, adjustment-out or return
  on those batches after the invoice). Editing rewrites the stock and ledger effects in one transaction (reverse + post again; the audit
  log keeps both). The new total may not fall below what is already paid on it. Cancelling reverses stock and balance; payments
  allocated to it become **unallocated credit** with the supplier (they settle the next invoices).
- **Due date**: invoice date + the supplier's payment terms; editable per invoice.

## 5. Payments, cheques, statement

- **Paying** (A14): choose the supplier → the unpaid invoices are listed (oldest first, with due dates) → tick invoices and amounts →
  payment rows (cash / transfer / our cheque, several allowed) → save. Money left over after the ticked invoices goes to the oldest
  unpaid ones; money left over after all invoices stays as **credit** (a negative balance), used by the next invoices automatically.
- **Paying a USD invoice in SDG** (or the reverse) converts at the **rate of the payment day**. The difference to the invoice rate is
  shown on the statement in SDG (what was really paid), like customers.
- **Our cheques** (A8): the cheque is recorded on the payment with our bank account, number and date. Treasury → **Our cheques** lists
  them with filters; **Clear** takes the money out of the bank account (the balance may not go below zero unless the user confirms);
  **Bounce** puts the amount back on the supplier and un-settles the invoices it paid, newest first. Both are final.
- **Supplier statement** (A11): like the customer statement: date range, opening balance of the range, each document with debit /
  credit / running balance in SDG and USD, pending cheques noted, total in Arabic words. **PDF** (A4, same engine as the invoice) and
  **Excel**, each document with its details (lines), as asked for customers in R14.

## 5b. Pay outstanding balances (A16)

One screen per side, built on the same payment rows (cash / bank transfer / cheque) and the same cheque rules.

**Customers: سداد مديونية عميل** (Customers page, new tab). This is the debt payment of plan 04 §3, built now:
- Choose the customer (autocomplete with the overdue badge). The screen shows the balance (SDG and USD), the pending cheques, and the
  unpaid invoices oldest first with their age.
- Enter the payment: one or more rows (cash SDG, bank transfer into a company account, or the customer's cheque). **Pay all** fills the
  amount that is still open.
- Save (one transaction, row locks): payment number `RCP-2026-000001` (yearly). Cash and transfers reduce the balance at once and go into
  the cash box or bank account. A **cheque** becomes an incoming cheque, **Pending**, and reduces the balance only when it **clears**.
- A **receipt (سند قبض)** opens for printing: company header, number, date, customer, amount in SDG and USD with the rate, Arabic words,
  method details ("خاضع لصرف الشيك" for cheques), balance before and after, the receiver, signature lines. Reprints are marked **نسخة**.
- The payment settles the customer's **oldest invoices first** (this is how the overdue alert already counts, plan 09 §8).

**Suppliers: سداد للموردين**. This is the payment of §5 with a shortcut:
- Choose the supplier. The unpaid invoices are listed with due dates; **Pay all outstanding** ticks them all, or the user ticks some (A14).
- Payment rows: cash (SDG), transfer from our bank account, or our own cheque (Pending until it clears, A8).
- A **payment voucher (سند صرف)** opens for printing, with the same layout as the receipt.

**Customers' cheques: clear or bounce** (Treasury → Incoming cheques; until now only a list):
- **Clear**: choose or confirm the deposit account. The money goes into that bank account and the **customer balance goes down**.
- **Bounce**: the customer's debt stays (it was never reduced). The invoice or payment it came from shows it as bounced.
- Both are final, like our own cheques.

## 6. Purchase orders (A11–A13)

- Created by the storekeeper (or anyone with the permission): supplier, lines (product, quantity, expected price), expected date.
- **Send for approval** → managers get a notification → **Approve** or **Reject** (with a reason); the creator is told the decision.
  Changing an approved order sends it back for approval.
- An approved order can be printed / saved as **PDF** to send to the supplier.
- **Receiving**: "New purchase invoice from order" fills the lines with the quantities not yet received; the user adjusts them to what
  arrived. Each invoice adds to the received quantities; the order becomes **Partially received**, then **Received** when everything has
  arrived, or the user **Closes** it (the rest is not coming). Cancelling an invoice gives its quantities back to the order.
- Orders never change stock, money or balances.

## 7. Due dates and reminders (A11)

- Each supplier has **payment terms** (days, 0 = due on the invoice date); the invoice's due date can be changed.
- A setting **"remind N days before due"** (default 3). The daily alert job (the one that checks stock and backups) creates one
  notification per supplier with the invoices due in N days or overdue, for the users who may pay suppliers. Paid invoices drop out.
- The suppliers list shows **due soon** and **overdue** amounts per supplier, sortable.

## 8. Screens (Desktop → **Suppliers** page, replacing the placeholder)

Tabs: **Suppliers** (list with balance SDG/USD, due / overdue, add / edit) · **Purchase invoices** (search; new; open → details,
attachments, edit / cancel / return) · **سداد للموردين / Payments** (pay outstanding; list; voucher) · **Purchase orders** (list by status; new; approve / reject) ·
**Supplier statement** (كشف حساب مورد; autocomplete, table, PDF, Excel) · **Returns**.
Treasury page gets a new tab **Our cheques** (clear / bounce), and **Incoming cheques** gets clear / bounce.
Customers page gets a new tab **سداد مديونية عميل** (pay outstanding; list of receipts; reprint).

## 9. Permissions and ready-made roles

| Permission | Meaning | Manager | Storekeeper | Accountant |
|---|---|---|---|---|
| `suppliers.view` | see suppliers and purchase documents (with costs) | ✓ | ✓ | ✓ |
| `suppliers.manage` | add / edit suppliers | ✓ | ✓ | ✓ |
| `purchases.invoices.create` | create purchase invoices (stock in) | ✓ | ✓ | |
| `purchases.invoices.edit` | edit / cancel an untouched invoice | ✓ | | |
| `purchases.returns.create` | purchase returns | ✓ | ✓ | |
| `purchases.orders.create` | create orders | ✓ | ✓ | |
| `purchases.orders.approve` | approve / reject orders | ✓ | | |
| `suppliers.pay` | supplier payments, money paid on an invoice | ✓ | | ✓ |
| `suppliers.statement` | supplier statement, PDF / Excel | ✓ | | ✓ |
| `treasury.cheques.out.manage` | clear / bounce our cheques | ✓ | | ✓ |
| `customers.payments.receive` | receive customers' debt payments, print the receipt | ✓ | | ✓ |
| `treasury.cheques.in.manage` | clear / bounce customers' cheques | ✓ | | ✓ |

The **Cashier** role also gets `customers.payments.receive` (customers pay their debt at the counter); you can remove it in Roles.

The administrator has everything, as always. All roles stay editable in Administration → Roles.

## 10. My proposals (confirm or correct)

| # | Proposal |
|---|---|
| P1 | **Build in two steps**, each tested by you before the next: **11a** suppliers, purchase invoices (with attachments, due dates, edit / cancel), payments, our cheques, statement PDF / Excel, reminders; **11b** purchase orders with approval and partial deliveries, and purchase returns. |
| P2 | **Supplier fields**: code (automatic), name (required, unique), phone (optional, unique), contact person, address, default currency, payment terms (days), notes, active. Excel import like customers. |
| P3 | The **supplier's invoice number** is required and unique per supplier (protects against entering the same paper invoice twice). |
| P4 | **Invoice date** = the date on the supplier's paper: may be in the past (entered late), never in the future. The USD rate used is the rate in force **on that date**. Stock moves at the moment of saving. |
| P5 | **Cash payments are in SDG** (the cash box holds SDG only, as in the POS); USD is paid by transfer from a USD account or a USD cheque. |
| P6 | An **invoice discount** (amount or %) is allowed on purchase invoices; it lowers the cost of the paid pieces proportionally. |
| P7 | A purchase invoice may also include products **without a supplier price list**: any active product can be bought. New products are created in Inventory first (not from the invoice). |
| P8 | **Attachments** can be added or removed later, even after the invoice can no longer be edited (it does not change stock or money). |
| P9 | A **purchase return** reduces what we owe. If the supplier pays money back, that is recorded as a **refund** (cash / bank in) on the return. |
| P10 | **Our cheque numbers** are unique per bank account; a cheque book is not tracked. |
| P11 | **Customer debt payment: maximum** = the balance minus the pending cheques (plan 04 Q5). Paying more is refused: customers do not get a credit balance. |
| P12 | **Dates**: a customer payment is dated **today** (no back-dating, like the POS). A supplier payment may be dated in the past (paid earlier, entered late), never in the future. |
| P13 | **Customer cheques** (plan 04): the value is fixed when the cheque is received (Q2). The deposit account must have the **same currency** as the cheque (K11). Post-dated cheques are allowed, and clearing before the cheque date asks for confirmation (K10). No bounce fee (K8). Clear and Bounce are final (K7). |
| P14 | A **bounced cheque** that paid an invoice puts the invoice's remaining amount back up (plan 04 Q10). Customer and supplier sides both work this way. |
| P15 | **Receipt and voucher paper**: A5. Same engine as the invoice; PDF save and reprint (counted, like invoices). |
| P16 | **Build order**: "Pay outstanding balances" goes into **step 11a**, with the customers' cheque clearing, because it shares the payment and cheque code with supplier payments. |

## 11. Tests (main cases)

Stock and cost per line (bonus at 0); batch merge with receipts; supplier balance = Σ ledger (SDG and USD); USD invoice at the date's rate;
paid at once + credit; allocation (chosen invoices, then oldest, then credit); edit / cancel allowed only while untouched (refused after a
sale); our cheque pending → cleared (bank −) / bounced (debt back, invoices un-settled); duplicate supplier invoice no. refused; due
reminders (N days, overdue, paid ones dropped); statement totals and PDF / Excel; orders: approval flow, partial deliveries, close, cancel
gives quantities back; returns (stock −, balance −, never more than received). Pay outstanding: customer payment (cash / transfer / cheque),
maximum = balance − pending cheques, receipt numbers yearly, oldest invoices settled first; customer cheque cleared (balance −, bank +)
and bounced (debt stays, invoice remaining back up); supplier "pay all outstanding"; voucher and receipt PDF; reprint marked نسخة. On MySQL: two invoices and a sale on the same batch at the
same moment, two payments on one supplier, double save.

## 12. Built — step 11a (2026-12-17)

- **Server:** `SupplierService` (suppliers, lookup, due amounts, statement with invoice details, settings, Excel import),
  `PurchaseService` (invoices: post at once, edit / cancel while the stock is untouched, attachments), `SupplierPaymentService` and
  `SupplierAccounts` (payments split over the chosen invoices then the oldest, exchange difference, our cheques clear / bounce),
  `SupplierLedger` (the only place where a supplier balance changes), `CustomerPaymentService` (debt payment, receipts, customers'
  cheques clear / bounce). Daily "supplier invoices due" alert. Migration `AddSuppliersAndPayments` (tables, role grants, settings row).
- **Desktop:** **Suppliers** page (suppliers, purchase invoices + invoice window, pay a supplier, payments, statement, import);
  **Customers → Debt payment** tab; **Treasury → Our cheques** tab and clear / bounce on incoming cheques; **Settings → Suppliers**
  (reminder days). Shared search box with dropdown and shared payment rows (cash / transfer / cheque).
- **Printing:** سند صرف / سند قبض on A5 (preview, print, PDF; later prints marked «نسخة»), supplier statement PDF with the invoices' lines.
- **Decisions taken while building** (to confirm with the client's test):
  1. The due reminder is **one daily summary** (how many invoices overdue / due soon, how many suppliers), not one alert per supplier.
  2. A **cash payment to a supplier is refused** when the cash box does not have the money (bank accounts may go below zero after a
     confirmation, as for cheques).
  3. Invoice **attachments** can be added / deleted by users who can enter purchase invoices.
  4. A cashier who takes debt payments needs only *customers.payments.receive* (the Customers page then shows only the Debt payment tab).
  5. Our cheque **lowers the supplier balance when it is written** and the **bank balance when it clears**; a bounced cheque puts the
     debt back (and the payment no longer settles those invoices).
  6. Clearing a cheque dated after today, or one that takes a bank account below zero, asks for a confirmation.
- **Tests:** 245 (in-memory + MySQL): supplier / purchase / payment / cheque / customer payment rules, concurrent payments and
  duplicate requests on MySQL, 6 MB attachment, voucher and statement PDFs.
