# Plan: Point of Sale (R4) + Incoming Cheques (R7)

Status: **proposal, partly answered (see Decisions below)**. No POS code has been written. POS waits for its dependency modules.

**2026-12-16:** the remaining questions were answered and the build plan is [plan 10](10-pos-plan.md) (POS now, with a minimal Treasury; this changes the order in §1).

## Decisions received (2026-12-15)

| # | Answer | Effect on this plan |
|---|---|---|
| D1 | **Dependencies first.** | Build order §1 is confirmed: Settings (company profile) + Exchange rates → Backup → Products & Inventory → Customers → Treasury → POS. |
| P1 | **Remainder always becomes customer debt**, for any customer. No credit limit. | Confirmation never blocks on an unpaid remainder; it posts `remaining_sdg` to the customer ledger. |
| P4 | **USD payments are converted to SDG** at the invoice rate and posted to the SDG cash box/accounts. | No USD cash boxes. `sales_invoice_payments` still stores the original currency, amount and rate. |
| P13 | **An "agency" is a client company that bought the product, and each client has its own installation and database.** One database = one company, one location (branches maybe later). | No `agency_id` anywhere; drop `agency_id?` from `sales_invoices`. The invoice header comes from the company profile (plan 03). |

| P5, K1, K3 | Answered by R7b/R8, see [plan 04](04-customer-accounts-and-cheques-plan.md) §9. | §9 below is replaced by plan 04 §2; confirmation also writes customer ledger rows. |

Still open: P2, P3, P6–P12, P14, P15, K2, K4, K5, C1, M1 (some are repeated in plan 04).

---

## 1. Blocking finding: the modules POS integrates with do not exist yet

The POS requirement says to integrate with *existing* Inventory/Products, Customers, Bank Accounts, Currency/Exchange Rates,
Notifications and Settings, and not to duplicate them. Only the foundation (users, permissions, audit, backup scripts) exists today.
POS cannot be confirmed end-to-end without at least:

| Dependency | Minimum POS needs from it |
|---|---|
| **Products & Inventory** | product (code, barcode, Arabic/English name, PCS unit, selling price SDG, active flag), stock balance per product, stock movements, cost (for profit reports) |
| **Customers** | customer (code, name(s), mobile; see C1), fast search, outstanding balance, debt ledger |
| **Exchange rates** | current SDG-per-USD rate, history, who changed it |
| **Treasury** | cash box(es), company bank accounts (R2), list of banks (for cheques), treasury transactions |
| **Notifications** | Incoming Cheques category (R7) |
| **Settings** | agency name, address, phone numbers (invoice header) |

**Proposed build order** (each one approved before the next, as per our workflow):

1. **Settings + Exchange rates**: small; needed by everything; hosts the Backup feature (R5)
2. **Automatic backup** (R5)
3. **Products & Inventory**: stock is the core of POS rules
4. **Customers** (R6)
5. **Treasury**: cash boxes, banks list, bank accounts (R2), cheques, Notifications
6. **POS** (R4 + R7 + videos)
7. Suppliers & purchases → 8. Expenses → 9. Reports → 10. **Slack integration (R9), last** ([plan 05](05-slack-integration-plan.md))

Alternative: build POS earlier with *minimal* versions of 3–5, and complete those modules later. This is faster to demo, but
those modules would then be designed around POS instead of their own requirements. **→ Decision D1.**

---

## 2. Invoice lifecycle and storage

- **Drafts are stored on the server**, in their own tables, separate from confirmed invoices. This gives restart recovery and
  works if the PC crashes. A draft stores customer, lines, discount, payment entries and notes. It is **auto-saved** about 1 s after each change.
  A draft has no stock, treasury, debt or cheque effect.
- **Confirmation** turns a draft into a `sales_invoices` row inside one transaction (§5). The draft keeps a link to the invoice
  (`confirmed_invoice_id`), which is what makes Confirm idempotent.

## 3. Proposed tables (POS-owned)

| Table | Key columns |
|---|---|
| `pos_drafts` | id, draft_no (`D-000123`), owner_user_id, customer_id NULL, discount_type, discount_value, notes, version, confirmed_invoice_id NULL UNIQUE, created/updated |
| `pos_draft_lines` | draft_id, line_no, product_id, quantity, bonus_quantity, unit_price_sdg |
| `pos_draft_payments` | draft_id, method, currency, amount, payment_date, reference, notes, bank_account_id NULL, bank_id NULL, cheque_no, transaction_no, cheque_date |
| `sales_invoices` | id, **invoice_no UNIQUE**, **draft_id UNIQUE**, invoice_date, **customer_id FK**, cashier_user_id, agency_id?, exchange_rate, subtotal_sdg, discount_type, discount_value, discount_sdg, discount_usd, net_sdg, net_usd, paid_sdg, paid_usd, remaining_sdg, remaining_usd, amount_in_words_ar, notes, status, confirmed_at |
| `sales_invoice_lines` | invoice_id, line_no, product_id, product_name_ar/en (snapshot), unit `PCS`, quantity, bonus_quantity, unit_price_sdg, line_total_sdg, unit_cost_sdg (for profit) |
| `sales_invoice_payments` | invoice_id, method, currency, amount_original, amount_sdg, amount_usd, exchange_rate, payment_date, reference, notes, bank_account_id NULL, incoming_cheque_id NULL |
| `incoming_cheques` (R7) | id, **bank_id FK**, cheque_no, transaction_no, amount_sdg, amount_usd, currency, cheque_date, customer_id FK, invoice_id FK, payment_id FK, received_at, recorded_by_user_id, status (`Pending`…), notes, version. **UNIQUE (bank_id, cheque_no)** |
| `document_sequences` | name (`sales_invoice`), year, next_value (locked during confirmation) |
| `sales_returns`, `sales_return_lines` | phase 2 of POS (§7) |

Plus rows written into other modules' tables on confirmation: `stock_movements` / `stock_balances` (Inventory),
`customer_ledger` (Customers), `treasury_transactions` (Treasury), `audit_logs`.

## 4. Calculations

```
line_total   = quantity × unit_price            (SDG only; bonus is free)
subtotal     = Σ line_total
discount     = fixed SDG amount  |  subtotal × percent / 100      (0 ≤ discount ≤ subtotal)
net_sdg      = subtotal − discount
net_usd      = net_sdg ÷ rate                  (once, on the invoice total)
payment_sdg  = amount (SDG payment)  |  amount × rate (USD payment)
paid_sdg     = Σ payment_sdg ;  remaining_sdg = net_sdg − paid_sdg   (must not be < 0)
```
All money is `decimal`. Rounding rules → question **P9**. *Amount in words*: an `IAmountInWords` service with an Arabic implementation
("… جنيه سوداني و… قرش"), tested against many amounts; English can be added later behind the same interface.

## 5. Confirmation (single transaction, exactly once, race-safe)

`POST /api/v1/sales/drafts/{id}/confirm` (with the draft version):

1. `SELECT … FOR UPDATE` on the draft. If already confirmed → return the existing invoice (a double-click or retry does nothing twice).
2. Validate the customer (exists, active), the lines (products active, qty > 0, PCS), the discount, the payments (required fields, active bank account,
   cheque unique per bank, total paid ≤ net), and the exchange rate.
3. Lock the stock balances of all products on the invoice with `SELECT … FOR UPDATE`, **ordered by product id** (prevents deadlocks).
   For each product, require `quantity + bonus ≤ available`. Otherwise **roll back** with a message naming the product, the requested quantity and the available quantity.
   A concurrent confirmation of the same product waits for the lock, then sees the reduced stock. This is the "second invoice is re-checked" rule.
4. Take the next number from `document_sequences` (row lock, so there are no duplicates and no gaps from concurrent confirmations).
5. Insert the invoice, lines, rate and payments; write stock movements and reduce balances; write treasury transactions (cash/transfer),
   incoming cheques (Pending, no bank balance change), and customer debt for the remainder (per **P1**); write audit entries.
6. Mark the draft confirmed → **commit**. Any failure → everything rolls back; the draft stays as it was.

## 6. Desktop UI (POS screen)

- **Tabs:** each tab = one draft with its own view model (customer, lines, discount, payments, notes); tabs never share state.
  The header shows the draft/invoice number, customer, status and unsaved indicator. Close with a warning if unsaved. Open drafts are reopened at start-up.
- **Customer dropdown:** server-side search as you type (250 ms debounce, top 20 matches), by name(s), mobile number or code; shows balance after selection.
  Indexed columns keep it fast with thousands of customers.
- **Product search:** an exact barcode match is added immediately (scanner-friendly); otherwise search by Arabic/English name or code.
- **Items grid:** Excel-like keyboard flow (Enter moves to the next cell), columns *Product, Unit (PCS), Qty, Price, Total, Bonus*.
- **Totals panel:** subtotal, discount (amount/%), net SDG, net USD, rate, amount in words.
- **Payments panel:** add/edit/remove entries; Cash / Cheque / Bank Transfer fields; totals per method; total paid and remaining (SDG + USD).
- **Confirm**, **Print preview**, **Print**.

## 7. Returns (phase 2 of POS, after the core is approved)

Request → authorized approval (`sales.returns.approve`); quantity per line ≤ sold − already returned (bonus included per **P6**);
reason; requester and approver recorded; stock restored on confirmation; refund or customer credit per **P3**; original invoice never changed.

## 8. A4 printing

- **Data and layout are separate:** `InvoicePrintModel` (all printable data, both currencies, payment summary, agency header with *all* phones)
  is built by the API; a template renders it.
- Proposed renderer: **QuestPDF** (precise A4, right-to-left Arabic, PDF output; preview = rendered pages in the app; printing through Windows).
  Its *Community* licence is free for companies under USD 1M annual revenue → **P12**.
- Until the client's custom design arrives: a plain, temporary layout with the required content only, clearly marked temporary. The real template plugs in later without code changes elsewhere.

## 9. Incoming cheques (R7), replaced by [plan 04](04-customer-accounts-and-cheques-plan.md) §2

- Cheque payment fields: **Bank** (from the banks list; authorized users can add banks), **Cheque No.**, **Transaction No.**, Amount (SDG/USD, stored in both),
  Cheque date, Notes. All required except Notes.
- Duplicate check, `UNIQUE(bank_id, cheque_no)`: checked while editing the draft (early message) and **enforced by the database at confirmation**.
- Created **only** in the confirmation transaction, status **Pending**, with no effect on any bank balance.
- Notifications → **Incoming Cheques**: newest first; search by cheque no., transaction no., bank, customer, invoice no.;
  filter by status, bank, cheque date; open the related invoice.
- Audit: creation (with invoice and user) and every change (old/new, user, time). This is the standard audit trail.
- Note: "bank" here means **the customer's bank** (a list of bank names), which is different from the **company's bank accounts** (R2).

## 10. Questions (answers needed before coding)

**Decision**
- **D1:** Build order (§1): dependencies first (recommended) or POS first with minimal dependencies?

**Payments, debt and currency**
- **P1:** When may an unpaid remainder become customer debt? Always / only for approved credit customers / with a credit limit? Is there a "walk-in / cash customer" record for anonymous sales?
- **P2:** Overpayment: block confirmation (requirement default), give change in cash, or keep the excess as customer credit?
- **P3:** Return refunds: cash, bank, customer credit, or the user chooses?
- **P4:** USD payments: a separate **USD cash box** and USD bank accounts, or posted into the SDG accounts at the invoice rate?
- **P5:** A cheque counts toward *Total Paid* and so reduces the customer's debt at confirmation, even while it is Pending. Correct?
- **P9:** Rounding: SDG with 2 decimals or whole pounds? USD 2 decimals? Is the amount in words written with piastres (قرش)?
- **P10:** Exchange rate: is the rate on the draft taken live and frozen **at confirmation** (as written), even if it changed while the draft was open?

**Discount, prices, bonus**
- **P6:** Discount on returns: proportional share of the invoice discount? Can bonus items be returned, and do they reduce the refund?
- **P7:** Who can give a discount, and is there a maximum % per role? Can the cashier edit the unit price? Is selling below cost allowed?
- **P8:** Bonus: entered freely by the cashier, or from rules/offers per product? Any limit?

**Invoice and documents**
- **P11:** Invoice number format (e.g. `INV-2026-000001`), and does it restart yearly? Can the invoice date be in the past?
- **P12:** Is QuestPDF acceptable (licence, §8)? Which printers are used (A4 laser)?
  After POS, the same PDF engine also produces the customer statement PDF with invoice details (R14, plan 09 §8.6).
- **P13:** **Agencies:** does each invoice belong to one agency (which header prints)? Do agencies share stock, customers and cash, or are they separate?
- **P14:** Drafts: visible only to their creator, or to all cashiers? Delete abandoned drafts after N days?
- **P15:** Cash box: one for the whole shop, or one per cashier/computer with daily closing?

**Cheques (R7)**
- **K1:** Statuses after *Pending* (e.g. Deposited / Cleared / Bounced / Returned to customer / Cancelled), and who may change each?
- **K2:** When cleared, which company bank account receives the money (chosen at clearing time)?
- **K3:** If a cheque bounces, does the amount go back to the customer's debt automatically? Any bounce fee?
- **K4:** Alert when the cheque date arrives (on the dashboard / at sign-in)? How many days before?
- **K5:** Does the Notifications section have other categories (low stock, due debts…)? We will design it as a general module.

**Customers (R6)**
- **C1:** "Save the client by 2 names and mobile number": does this mean **two names per customer** (e.g. Arabic and English, or personal name and
  business name), or **name + mobile number**? Is the mobile unique? Can a customer have more than one number?

**Missing text**
- **M1:** Section 12 (bank accounts) was cut off after "Individual bank account statements." Please resend the rest.
