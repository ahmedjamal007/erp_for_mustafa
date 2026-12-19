# Plan 14: Sales returns (إرجاع الفواتير)

Status: **approved 2026-12-20** (all proposed answers to Q1–Q8 accepted), **built** (§4). Requirement: R24 in [REQUIREMENTS-LOG.md](../REQUIREMENTS-LOG.md).
The client's request (2026-12-20):

- The user enters the invoice number; the full invoice is shown. They choose items with a quantity each, or return the whole invoice.
  An optional return reason.
- Sales invoices only. Returned quantities go back into stock. At most the quantity sold minus what was already returned from that invoice.
- The original invoice's prices and exchange rate, not today's.
- If the invoice still has an unpaid balance, the return lowers the customer's debt first; what is left is refunded to the customer from
  the cash box.
- The original invoice is never changed. The return is its own record, linked to the invoice, with the date and the user.

## 0. What the code has today (checked 2026-12-20)

| Item | Today |
|---|---|
| Invoice lines | One product + **one batch** per line, paid quantity and bonus quantity separate, unit price in SDG, unit cost. Invoice-level discount (amount or %) on the subtotal. |
| Stock | Movement type `SaleReturn` already exists (unused). Stock changes under row locks in one transaction. |
| Customer ledger | Entry type `Return` already exists (unused). The unpaid part of each invoice comes from the ledger (`CustomerDebts`): money that belongs to an invoice settles that invoice first, other money the oldest debts. |
| Cash box | SDG and USD boxes (plan 12d); every cash-out is refused when the box has too little. |
| Invoice | Fields are fixed at confirmation (paid, remaining, balance before/after). |

## 1. Proposal

### 1.1 Screen
A new tab **"Returns" (المرتجعات)** in the Sales (POS) page, beside "Pending invoices" and "Sales invoices", plus a **"Return"** button in
the invoice details window (opens the tab on that invoice).

1. **Invoice number** box (scanner or typing) → the invoice is shown: number, date, customer, cashier, net, paid at the sale, what is still
   unpaid on it today, and earlier returns of this invoice.
2. **Lines grid**: product, batch, expiry, sold (paid + bonus), already returned, can still return, **return qty**, **return bonus**,
   unit price, value. A **"Return all"** button fills every line with what can still be returned.
3. **Reason** (optional, up to 300 characters).
4. **Summary (live)**: return value (SDG, and USD at the invoice's rate) → *lowers the debt by X* · *refund in cash Y*.
5. **Confirm return** asks once, saves, and offers to print the return voucher.
6. Below: the list of returns (today by default; search by number, customer, date).

### 1.2 Value of a return
- Each returned piece is worth its line's **unit price on the invoice**, less its share of the invoice discount
  (`value = qty × unit price × net ÷ subtotal`). Returning everything gives exactly the invoice's net. Bonus pieces are worth 0.
- The USD value uses the **invoice's exchange rate**.
- Rounding to the cent; the last return that empties the invoice takes the remainder so the returns never add up to more than the net.

### 1.3 Money
1. **Lowers the debt first**: up to what is still unpaid on *this* invoice today (from the ledger, after later payments).
2. **The rest is refunded in cash from the SDG cash box** (see Q4). Refused if the box has too little (as for every cash-out).
3. Walk-in (cash) customer: never has debt, so everything is refunded.

### 1.4 Records (nothing on the original invoice changes)
- **Return** `RET-2026-000001`: invoice, customer, date and time, user, reason, invoice rate, value SDG and USD, debt lowered, cash refunded.
- **Return lines**: the invoice line, product, batch, quantity, bonus, unit price, value, unit cost (from the invoice line).
- **Stock**: `SaleReturn` movements back into **the same batch** the line was sold from.
- **Customer ledger**: a `Return` credit for the whole value, tied to the invoice (so it settles that invoice first); if cash is refunded, a
  `Refund` debit for that amount. The statement shows both; the balance moves only by the debt part.
- **Treasury**: a new movement type "sale return refund" out of the cash box.
- All in one transaction with row locks (invoice, batches, customer, cash box), with a request id so a double click saves once.

### 1.5 Permission
New permission **`sales.returns`** ("Sales returns"). Administrators have it; give it to other roles in Users & roles.

## 2. Questions (proposed answers in **bold**)

- **Q1. Discount.** Does a returned item give back its price **less its share of the invoice discount** (proposal), or the full line price?
- **Q2. Bonus pieces.** **The user enters returned bonus pieces separately; they are worth 0** (proposal). Or should bonus come back
  automatically in proportion (e.g. return 5 of 10 paid → 1 of 2 bonus)?
- **Q3. Leftover with other debts.** The leftover after this invoice's unpaid part: **refund it in cash** (as asked), or first use it on the
  customer's **other** unpaid invoices and refund only what is still left?
- **Q4. Refund currency.** **Always SDG from the SDG cash box** (proposal), or may the user refund in USD (at the invoice's rate) from the
  USD cash box?
- **Q5. Time limit.** **No limit** (proposal), or only within N days of the sale?
- **Q6. Who may return.** **Anyone with `sales.returns`, any invoice** (proposal), or a cashier only their own invoices?
- **Q7. Return voucher.** **A printable return voucher** (preview / print / PDF, like the invoice), proposal; or no print?
- **Q8. Reports.** **Sales reports count sales minus returns; today's summary in "Sales invoices" (R20) gets one more figure: "Returns: n ·
  amount"** (proposal). Or leave the summary as it is?

Things decided by the rules (no question): returned stock goes back into the batch it was sold from, even if that batch has expired
(the expiry alerts show it); a cheque still pending on the invoice counts as unpaid, so a return lowers that debt first.

## 3. Build (after approval)

| Layer | Work |
|---|---|
| Domain | `Sales/SalesReturn`, `SalesReturnLine`; `CustomerEntryType.Refund`; `TreasuryMovementType.SaleReturnRefund`; number sequence `RET`. |
| Infrastructure | Configurations (`sales_returns`, `sales_return_lines`, indexes on invoice, date, request id), migration `AddSalesReturns`. |
| Application | `Sales/SalesReturnService`: load invoice for return (returnable quantities, unpaid part), create (validation, value, stock, ledger, cash), list, get, print; `CustomerDebts` ties `Return` credits to their invoice. |
| Contracts / Api / ApiClient | DTOs, `ApiRoutes.Sales.Returns…`, `SalesReturnsController` with `[HasPermission(Sales.Returns)]`, `SalesApi` methods; `Permissions.Sales.Returns`. |
| Desktop | `Modules/Sales/ReturnsView` + view model (tab), "Return" button in the invoice details window, voucher printing, strings in Arabic and English. |
| Tests | Partial and full returns; limits (never more than sold − returned, bonus apart); value with discount and the invoice rate; debt first then cash; walk-in customer; cash box too low refused; same request once; original invoice unchanged; stock and ledger match; permission. |
| Video | Returns is a POS feature: a Remotion video (docs/FEATURE-VIDEOS.md), after the client's POS test like the others. |

## 4. Built (2026-12-20)

| Part | What |
|------|------|
| Database | Migration `AddSalesReturns`: tables `sales_returns` (number `RET-yyyy-nnnnnn`, invoice, customer, user, date, reason, invoice rate, value SDG/USD, debt lowered, cash refund, request id, print count) and `sales_return_lines` (invoice line, product, batch, quantity, bonus, unit price, value, unit cost). `sales.returns` is not given to any role: the administrator has it; others get it in Users & roles. |
| Money | `ReturnMath` (Contracts, shared by the screen and the server): line value = qty × price × net ÷ subtotal (Q1); emptying the invoice gives back exactly what is left of the net; the value lowers this invoice's unpaid part first, the rest is a cash refund in SDG from the SDG cash box (Q3, Q4), refused if the box holds less. |
| Ledgers | Customer: a `Return` credit for the whole value (USD at the invoice rate) and, for the cash part, a `Refund` debit; `CustomerDebts` nets them, so a refund never becomes a debt and never settles other invoices. Treasury: `SaleReturnRefund` out of the SDG box. Stock: back into the same batch at the line's cost (`SaleReturn` movement). One transaction; the customer row is locked first, so two returns of the same invoice wait for each other. |
| Screens | Sales → **Returns** tab (needs `sales.returns`): invoice number (or only its digits for this year), invoice header with unpaid part and earlier returns, lines with returnable quantities, return qty / bonus, "Return the whole invoice", optional reason, live value and debt / cash split, confirm, offer to print; list of returns by date or search with preview / print / PDF. Invoice window: **Return items…** button. The Sales invoices summary adds "Returns: n · amount" (Q8). |
| Voucher | `ReturnPdf` «إشعار مرتجع مبيعات», A4 like the invoice; the second print says «نسخة» (Q7). |
| Tests | `SalesReturnTests` (8) and `ReturnPdfTests` (2): debt first then cash, stock and ledger match, invoice unchanged; limits and bonus apart; discount share and invoice rate, returns add up to the net; cash box too low refused; walk-in refund and repeated request; refund is not a debt; USD balance at the invoice rate; digits-only lookup; today's summary and the list. |
| Not yet | The Remotion video (with the other POS videos, after the client's POS test). |
