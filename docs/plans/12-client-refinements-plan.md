# Plan: Client refinements, round 1 (POS, Inventory, Customers, Suppliers)

Status: **approved** (2026-12-17, "go", with the proposals below as the answers) · **steps 12a–12e built, awaiting the client's test**.
Q3 answered 2026-12-17: gifts may have buying price 0. Q4–Q7 answered 2026-12-19 (§3a). Q12d-1 answered 2026-12-19 (§3b). Q8 answered 2026-12-19 (§4). Requirement: R18 in [REQUIREMENTS-LOG.md](../REQUIREMENTS-LOG.md).
These are changes to modules that are already built (plans 06, 09, 10, 11). Following the one-module-at-a-time rule, they are built
in five steps (re-split 2026-12-19: USD cash needs a USD cash box, so payments became their own step). The client tests each step
before the next one starts:

| Step | Module | Items |
|---|---|---|
| 12a | POS | §1 validation only after Confirm |
| 12b | Inventory | §2 buying and selling price required on receipts; selling price shown everywhere |
| 12c | Customers | §3 USD debt at historical rates (list, statement header, debt payment, overdue list with "Dollar account") |
| 12d | Treasury + payments | §3b USD cash box; on every payment screen (POS, debt payment, supplier payment, purchase invoice) choose the method, then the currency; Confirm disabled with a tooltip until both are chosen |
| 12e | Suppliers | §4 smaller purchase invoice window, summary, payment currency, new product from the invoice |

## 0. What the code does today (checked 2026-12-17)

| Item | Today |
|---|---|
| POS errors | After each autosave the server returns the draft's warnings, so an empty draft already shows *"Choose the customer"*, *"Add at least one item"*, and payment errors in red. |
| Receipts | Each line has a buying price (0 is accepted) and **no selling price**. The product has one selling price (`RetailPriceSdg`). It is shown in the products list and the purchase invoice, but **not** in the product picker, the POS search, stock receipts or the movement card. |
| Customer USD | The balance is kept in **SDG**. The USD figure is `balance SDG ÷ today's rate` (Customers list, statement header, debt payment). Each ledger entry and each sales invoice already stores its own rate and USD amount, so the historical USD can be calculated **without a new column**. |
| Debt payment | **Pay all** creates a **Cash** row on its own. Cash is SDG only (plan 11 P5). The currency is chosen only for a cheque. A transfer takes the bank account's currency. |
| Overdue list | Columns: customer, mobile, overdue SDG, days. No USD. |
| Purchase invoice | A 1280 × 820 window with the lines on the left and a 340 px payment panel on the right. Totals are one line of text. Paid-at-once rows: cash is SDG, USD only by transfer or cheque from a USD account. New products **cannot** be added from the invoice (plan 11 P7). |

## 1. POS: validation only after Confirm (12a)

Proposal:
- An **input error** (*no customer, no items, payment amount / account / cheque details missing*) is **not shown** while the user works.
  On **Confirm**, all of them are shown together (under the invoice and in the "fix these first" message) and the wrong fields are
  outlined in red. Once Confirm has been pressed, the list updates live as the user fixes each one. It hides again on a new or reloaded draft.
- **Business alerts stay live** because they help while selling, and the client asked for real-time stock (tested 2026-12-16):
  not enough stock, expired batch, overdue customer, sold below cost, discount above the limit, no exchange rate.
- Server-side checks do not change. Only the display changes.

**Built (12a, 2026-12-17):** `DraftWarningCodes` (Contracts) lists the input codes: NoCustomer, NoLines and the payment codes (amount, transfer account / currency / reference, cheque bank / details, deposit account, cheque twice / already recorded). The POS holds them back until the first Confirm on that invoice tab. After that they show and clear live. The customer box, the product search and the faulty payment rows are outlined in red. Discount above the limit, non-cash overpayment, stock, expiry, overdue, below cost and missing rate stay live. No text changes. Test: `An_empty_invoice_has_only_input_warnings_which_the_desktop_holds_back_until_confirm`. Videos 01, 06 and 08 (not made yet, plan 10 S6) must show this behaviour.

**Q1.** Is this split right: input errors hidden until Confirm, business alerts still live? Or should **every** message wait for Confirm?

## 2. Inventory: buying and selling price on receipts (12b)

Proposal:
- The receipt line (and the opening-stock form and Excel import) gets a **selling price** column. It is pre-filled with the product's current
  selling price. Both prices are **required**.
- The product keeps **one selling price** (as today). A different price typed on a receipt **updates the product** when the receipt is
  saved, and the price history keeps the old one. The purchase invoice already works this way (plan 11 A7). Only users who may manage
  products can change it. Other users see it read-only.
- The receipt stores the selling price per line, so the receipt and its PDF show it later.
- The selling price is shown wherever a product appears: product picker, POS search results, receipt lines, movement card, inventory
  reports (already in the products list and purchase invoice).

**Built (12b, 2026-12-17):** answers used: Q2 = one selling price per product (proposal); Q3 = buying price required, **0 allowed** (gifts), selling price required and **above zero**. Receipt lines store `retail_price_sdg` (migration `AddReceiptSellingPrice`, empty for older receipts). The form pre-fills the product's price; it is read-only without *inventory.products.manage*. The buying price starts empty, so it has to be typed. A different price updates the product with a history entry "Stock receipt SR-…". One product cannot have two prices on one receipt. **Excel opening import**: a new product needs a price above zero; for an existing product a price in the row replaces the current one and an empty cell keeps it (the product must already have a price). Shown in: receipt form and details, product picker (every Inventory tab), movement card header. It was already shown in the products list, stock report, POS search and purchase invoice. **Not changed:** the purchase invoice still allows an empty "new selling price" (keeps the current one); whether a product with price 0 must get a price there is for 12d.

**Q2.** One selling price **per product**, updated by the receipt? Or a selling price **per batch**, where each batch sells at the price
it was received with? (Per batch is a much bigger change: the POS would have to choose a price by batch.)
**Q3.** "Required" means **above zero**? Then free stock (gifts, samples) can no longer be received at cost 0. Should gifts be allowed
cost 0 (only the selling price required > 0)?

## 3. Customers and debts (12c)

### 3.1 / 3.4 USD at the historical rate

Proposal (the debt stays in **SDG**, as today):
- Payments settle the **oldest debts first**, the same rule the overdue alert already uses.
- The USD balance = Σ over the debts that are still open of **(what is still unpaid in SDG ÷ that debt's own rate)**.
  Example: invoice A 100,000 SDG at rate 500 (= 200 USD), invoice B 60,000 SDG at rate 600 (= 100 USD), payment 50,000 SDG.
  A has 50,000 SDG left → 100 USD. B is untouched → 100 USD. **Balance 110,000 SDG = 200 USD**. Today's rate is not used.
- Used in: Customers list (USD column and the total), statement header, debt payment screen, overdue customers.
- **Overdue customers** gets a **USD** column: the overdue part (debts older than N days) in USD the same way, plus the whole balance in
  USD if you want both.
- The statement's transactions table does not change (3.2).

**Q4.** This is the key question. **Is the customer's debt in SDG or in USD?**
- (a) **SDG** (proposal above): the customer owes the SDG amount. The USD figure is only for information, at each invoice's rate. If
  the customer pays in USD, the dollars are converted at **today's** rate, as today.
- (b) **USD for USD invoices**: the customer owes dollars, so 200 USD paid later clears 200 USD whatever the rate. This changes how the
  balance is kept (two balances, payments in either currency) and is a much larger change.

**Q5.** In the overdue list: USD of the **overdue part** only, of the **whole balance**, or both?

### 3.3 Debt payment: choose method, then currency

Proposal:
- **Pay all** no longer creates a Cash row. The user picks the **method** (Cash / Bank transfer / Cheque), then the **currency** (SDG / USD),
  then the amount. **Pay all** then fills in the open amount in that currency (at today's rate for USD).
- **Confirm payment** stays disabled until each row has a method and a currency. Its tooltip says: *"Choose the payment method and
  currency first."* (Arabic and English.)
- For a transfer or cheque, the bank account list shows only accounts in the chosen currency.

**Q6.** **Cash in USD**: today the cash box holds SDG only. Should cash be possible in USD? If yes, we add a **USD cash box** (Treasury
change: its own balance, movements and daily totals). If no, Cash fixes the currency to SDG on its own.
**Q7.** Should the same "choose method and currency" rule also apply to **paying a supplier** and to **POS payments**? They use the same
payment rows.

### 3a. Client answers (2026-12-19)

| # | Answer |
|---|---|
| Q4 | **SDG debt, each sale converted at its own rate.** "Invoice 12,000 SDG at rate 12,000 = 1 USD." Example: 300,000 SDG at 3,000 = 100 USD and 350,000 SDG at 3,500 = 100 USD → **650,000 SDG / 200 USD**. A payment of 300,000 SDG settles the oldest debt fully and the second stays. |
| Q5 | Overdue list: a checkbox **"Dollar account" (حساب دولار)**. Checked = only the USD debt is shown; unchecked = SDG. |
| Q6 | **Yes, cash in USD**, also in the POS (today the POS "Cash USD" row only converts dollars into the SDG cash box). |
| Q7 | **Yes**, "choose method, then currency" also on supplier payments and POS payments. |

**Built (12c, 2026-12-19):** `CustomerDebts` (Application/Customers) is now the one place that works out which debts are open:
money paid on an invoice (at the sale, or its cheque when cleared) settles **that** invoice; all other money settles the oldest debts
first; a debt's open USD = its USD value × open SDG ÷ its SDG amount. Used by the customers list (USD column), customer details,
statement header (today's balance, and the closing balance as at the period's end), debt payment (balance, open invoices with a
"Remaining (USD)" column) and the overdue alert. **Overdue customers**: "Dollar account" checkbox switches the overdue amount, balance
and total between SDG and USD. Today's rate is no longer used for any customer USD figure. Tests: the client's example, a sale paid at
the counter, a cleared invoice cheque, a statement ending in the past.
*Behaviour change to confirm:* before, money paid at the counter on a new sale also covered **older** debts in the overdue alert (so a
customer could look not overdue while an old invoice was unpaid). Now it settles the new invoice only, and the old one stays overdue.

### 3b. Step 12d: USD cash box and payment screens (proposal)

- **Treasury**: a second cash box **"Cash box (USD)"**, its own balance and movements, shown next to the SDG cash box (same screens,
  opening balance entered the same way).
- **POS**: a cash row in USD puts **dollars into the USD box** (today they are converted into the SDG box). The customer's account
  still gets the SDG value at the invoice's rate, as today.
- **Debt payment**: cash in USD goes into the USD box; the customer's SDG debt goes down by the amount × **today's rate** (the debt is
  in SDG, Q4), and the receipt shows both.
- **Supplier payments** (and paid-at-once on a purchase invoice): cash in USD comes out of the USD box, refused when the box does not
  have it (as for SDG, plan 11 decision 2).
- **All payment screens** (POS, debt payment, supplier payment, purchase invoice): adding a payment asks the **method** first, then the
  **currency**; no row is created as Cash by itself ("Pay all" fills the amount only after both are chosen). Transfers and cheques list
  only accounts in the chosen currency. **Confirm** stays disabled until every row has both; its tooltip: *"Choose the payment method
  and currency first."*

**Q12d-1.** **Change in the POS**: when a customer pays in USD cash and the total is less, is the change given in **SDG** from the SDG
box (as today), or in **USD** from the USD box? Proposal: **SDG**, as today.

**Q12d-1** answered 2026-12-19: change is given in **SDG** from the SDG box (as today).

**Built (12d, 2026-12-19):**
- **Data**: `cash_boxes` gets `currency`; `balance_sdg` is renamed `balance` (in the box's currency). Migration `AddUsdCashBox` (the existing
  row becomes the SDG box). Start-up creates box 2 **"خزينة الدولار"** (USD). Neither box has an opening-balance entry, the same as the SDG box
  has always had; both start from their movements. The treasury ledger refuses a movement whose currency differs from the box's.
- **POS**: dollars paid in cash go into the USD box. SDG cash minus the change goes into the SDG box. The change is always SDG, so a USD-only
  payment with change makes an SDG **out** movement (the change) on the same invoice. The customer's account is unchanged (SDG at the invoice's rate).
- **Debt payment**: cash in USD is accepted, goes into the USD box, and lowers the debt by amount × today's rate. The receipt already lists each
  part in its own currency with the SDG / USD totals and the rate.
- **Supplier payment / paid at once**: cash in USD comes out of the USD box; refused (early, and again under the lock) when the box has too little.
  The supplier payment screen shows both cash balances.
- **Treasury → Cash box**: a box picker (SDG / USD) with both balances; the movements of the chosen box.
- **All four payment screens**: the buttons choose the method (+ Cash, + Transfer, + Cheque; the POS lost "+ Cash SDG / + Cash USD"); each new row
  then waits for the currency (the amount box is locked and a red "Choose the currency" shows). Accounts list only that currency.
  Nothing is cash by itself: **Pay all** fills the last row whose currency was chosen (USD rounded down to the cent), or says *"Choose the payment
  method and currency first."* when there is none. In the POS, choosing the currency suggests the amount still due (as the add buttons did before).
  **Confirm / Save is disabled** while a row has no currency; its tooltip then says *"Choose the payment method and currency first."* (Arabic and English).
  The POS saves only rows with a currency, so the server's payment numbers count those rows.
- Tests: `Dollars_go_into_the_usd_cash_box_and_the_change_comes_out_of_the_sdg_box`, `Usd_cash_leaves_the_usd_cash_box_and_is_refused_when_the_box_has_too_little`,
  `Dollars_paid_on_a_debt_go_into_the_usd_cash_box_and_lower_the_debt_at_todays_rate`; balance-equals-movements check per box. The test that
  said USD cash is refused was replaced.
- **Not checked by tests**: the desktop screens (there are no desktop tests). The POS does not stop the SDG box going below zero when the change
  is larger than what the box holds (the same as before 12d).

## 4. Suppliers and purchases (12e)

### 4.1 Window layout
Proposal: a window about **1100 × 700** that opens centred (not full screen). A compact header (supplier, numbers, dates, currency and
rate in two rows). The lines grid takes the full width, with the less-used columns (last cost, margin) narrower. Below it: alerts, then the
**summary** (4.2) and the **payment** section side by side. The 340 px side panel goes away. It scrolls on small screens.

### 4.2 Summary (below the alerts, live)
Items · Total SDG · Total USD · Exchange rate. It updates on every change to a line, quantity, price or discount.

**Q8.** "Total items": the **number of lines** (products), or the **number of pieces** (and should bonus pieces count)?
**Answer (2026-12-19):** show **both**: the number of lines and the total pieces, with the **bonus pieces shown separately** (e.g. *"5 items · 120 pieces + 10 bonus"*).

### 4.3 Payment currency
Proposal: each paid-at-once row has a **currency** (SDG / USD). The screen shows the invoice total in both currencies, and **Pay all**
fills in the remaining amount converted to the chosen currency. The conversion uses **the invoice's rate**, since the payment is made with
the invoice. The row stores amount, currency and rate. A later payment (Suppliers → Pay a supplier) still uses the payment day's rate
(plan 11 §5).

**Q9.** Is the invoice's rate right for paying at once? The rate of a back-dated invoice is the rate of its date (plan 11 P4).
(Cash in USD depends on Q6.)

### 4.4 New product from the invoice
This replaces plan 11 P7 ("new products are created in Inventory first").
Proposal: a **"New product"** button next to the product search opens a small form: name (Arabic, required), English name,
category, barcode, has expiry date, selling price (required), minimum stock. The code is automatic. On save, the product is created and
**added as a line** of the current invoice. If the invoice is not saved, the product still exists but has no stock. Only users who may
manage products see the button.

**Q10.** Are those fields enough for a quick add, or do you want the full product form?

### 4.5 Built (12e, 2026-12-19)
- Q9 and Q10 follow the proposals (plan approved "with the proposals as the answers").
- Window 1100 × 700, centred on the main window; header in two rows (supplier, supplier's no., dates / currency, rate, discount, notes);
  lines full width; below: alerts, then the summary card and the payment section side by side (saved invoice: settlements,
  attachments, cancel). The payment / attachment part scrolls on small screens.
- Summary (live): "5 item(s) · 120 piece(s) + 10 bonus", subtotal, discount, total SDG, total USD, rate of the invoice date, and
  "paid now / on credit". New `GET /purchases/rate?date=` gives the rate in force on a date (a future date gets today's).
- Paid at once: converted at the invoice's rate on screen ("Pay all" fills the rest in the chosen currency) and on the server
  (`SupplierAccounts.PayAsync(fixedRate)`); the payment is dated today. A later payment still uses its own day's rate.
- "+ New product" (users who may manage products): Arabic name, English name, category, barcode, has expiry, selling price (> 0),
  minimum stock; saved through Inventory, then added as a line. Without saving the invoice it exists with no stock.
- Tests: `Money_paid_with_a_back_dated_invoice_is_converted_at_the_invoice_rate`, `The_invoice_screen_gets_the_rate_of_the_invoice_date`.

## 5. Data changes

- `stock_receipt_lines.retail_price_sdg` (12b).
- Supplier payment parts / purchase paid-at-once rows: store the **rate used** per row (12d).
- No new column for 3.1: the historical USD comes from the ledger rates. If Q4 = (b), a separate design is needed.
- If Q6 = yes: USD cash box (Treasury).

## 6. Tests

POS: an empty draft shows no input errors, Confirm shows them all, and business alerts still show live. Receipts: prices required and the
product price updated with history. Historical USD: several debts at different rates, partial payments oldest-first, and a change to
today's rate leaves the result unchanged. Overdue USD column. Debt payment: Confirm disabled without method or currency. Purchase summary
totals and conversion at the invoice rate. Quick-add product appears on the invoice and in Inventory.
