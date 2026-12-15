# Plan: Products & Inventory (build step 3)

Status: **approved, implemented and tested by the client 2026-12-15** (proposals in §9 accepted, I9b and I22 later changed)
(migration `AddInventory`; tests in `tests/MedicalTrading.Tests/Inventory`).

Implementation notes (decided during build):
- Stock changes run in READ COMMITTED transactions and lock the product rows (`SELECT … FOR UPDATE`, id order) before reading
  batches, so a concurrent change can never be overwritten. Proven on MySQL by an opt-in test (two conflicting approvals: exactly one
  succeeds; ten simultaneous receipts into one new batch: one batch, every piece counted). The database also refuses a negative batch quantity.
- Receipts, adjustment requests and the import carry a request id: sending the same request twice saves it once.
- Batch quantity changes are recorded in the stock movements, not duplicated in the general audit log.
- Desktop: one Inventory page with 7 tabs (Products, Categories, Stock receipts, Adjustments, Movement card, Reports, Import);
  editors are panels inside the tabs, no pop-up windows. Settings → Inventory holds the expiry warning days.
- The Excel file is read on the desktop and every row is checked on the server; the template headers are English keys with the
  Arabic name in brackets.

## 1. Answers received (2026-12-15)

| # | Answer |
|---|---|
| I2/I3 | Product **code numbered automatically**; **one barcode** per product (optional, the manufacturer's). |
| I5 | **Pieces only (PCS)**: bought and sold in pieces; no unit conversions. |
| I6 | Two prices per product: the **buying price (cost)**, which the client called "wholesale price", kept to calculate **profit**; and the **retail selling price**, the price POS uses. No separate wholesale selling price. |
| I7 | Prices in **SDG**. |
| I9 | **Batch and expiry are tracked**; the **cashier chooses the batch** on each invoice line. |
| I9b | ~~Expiry date required on every receipt~~ **Changed 2026-12-15:** some items have no expiry. Each product has **"Has expiry date"** (default on): required on its receipts when on, never asked when off. In the import, a new product without a date has no expiry (all its rows must agree). Batch number optional. |
| I9c | Expired batch at the point of sale: **warn only**, the sale is allowed. |
| I9d | The expiry warning period is a **setting in the app**. |
| I12 | Opening stock: **Excel import** for the bulk **and** a form for corrections. |
| I13 | Stock adjustments: **request + manager approval**. |
| I17 | Profit uses the **cost of the batch sold**. |
| I18 | Stock comes in from **Inventory (stock receipts)** and later **also from the Suppliers module** (purchase invoices). |

Also known: POS needs `quantity + bonus ≤ available` (stock never below zero on a sale); returns put stock back; one location per
database (plan 02, P13); every operation behind an API endpoint and every document through shared templates (plan 05 §5).

## 2. Concepts

- **Product**: what is sold (code, names, barcode, category, retail price, minimum stock). It has **no quantity of its own**.
- **Batch (lot)**: a quantity of one product with one **expiry date**, an optional **batch number** and its own **buying price**.
  All stock lives in batches. Product quantity = sum of its batches.
- **Stock movement**: every change of a batch quantity (opening, receipt, sale, sale return, adjustment, later purchase). Append-only;
  the product movement card (كارت صنف) and all stock reports read it.

**Which receipts go into the same batch?** Same product + same batch number (or both empty) + same expiry date = the **same batch**.
If the buying price differs, the batch cost becomes the **weighted average** of the quantities received (proposal, §9 I23). This keeps
the cashier's batch list short and unambiguous (they choose by expiry / batch number, not by price).

## 3. Tables (DB design)

All `AuditableEntity` (created/updated by, version, audit trail). Money `decimal(18,4)` SDG; quantities whole pieces (`int`).

| Table | Key columns | Notes |
|---|---|---|
| `product_categories` | name_ar, name_en, is_active | one level (§9 I4) |
| `products` | **code** (unique, automatic, e.g. `P000123`), **barcode** (unique when set), name_ar (required), name_en, category_id, manufacturer, **retail_price_sdg**, min_stock_qty, notes, **is_active** | never deleted once used, only disabled (§9 I22) |
| `product_price_changes` | product_id, old/new retail price, changed_by, changed_at, reason | price history (§9 I8) |
| `stock_batches` | product_id, batch_no (nullable), **expiry_date**, **unit_cost_sdg**, **quantity_on_hand**, first_received_at | unique (product, batch_no, expiry); `quantity_on_hand ≥ 0` |
| `stock_movements` | batch_id, product_id, occurred_at, **type** (Opening, Receipt, Sale, SaleReturn, Adjustment, Purchase…), quantity (+/−), unit_cost_sdg, balance_after, source document (type + id + number), user | append-only |
| `stock_receipts` + `stock_receipt_lines` | number `SR-000001`, date, kind (Opening / Receipt), notes · lines: product, batch_no, expiry, quantity, unit_cost | posted on save |
| `stock_adjustments` + `stock_adjustment_lines` | number `ADJ-000001`, **reason**, status **Pending → Approved / Rejected**, requested_by/at, decided_by/at, decision note · lines: batch, quantity change (+/−) | stock changes only when approved |
| `number_sequences` | name, next_value | document numbers, row-locked when used |
| `inventory_settings` (single row) | **expiry_warning_days** (default 90) | edited in Settings → Inventory |

## 4. Rules

- **Every stock change** (receipt, approved adjustment, and later sale/return/purchase) runs in **one transaction** that locks the affected
  batch rows with `SELECT … FOR UPDATE` in batch-id order, checks `quantity_on_hand ≥ 0` after the change, writes the movement and
  updates the batch. Otherwise nothing is saved and the message names the product, batch and available quantity.
- **Stock receipt**: each line finds or creates its batch (§2), adds the quantity, updates the batch cost (weighted average), writes a
  `Receipt` movement. The **opening stock** import and form create a receipt of kind `Opening`.
- **Adjustment**: a request with a reason and lines (+/−) changes nothing. **Approve** applies it in one transaction (re-checking stock at that
  moment); **Reject** records the decision. A user cannot approve their own request (§9 I13b).
- **Expiry**: a batch is *expired* when `expiry_date < today` and *expiring soon* when within `expiry_warning_days`. POS (later) warns on an
  expired batch but allows the sale (I9c); the expiring-soon report and the batch picker show both states.
- **Profit** (later, POS): each sold line keeps the cost of its batch at the moment of sale.
- **For later modules**, Inventory offers one service: receive into batches, issue from a chosen batch, return to a batch, all inside the
  caller's transaction. POS and purchase invoices use it; no other module touches stock tables (ARCHITECTURE §3).

## 5. Opening stock import (Excel)

1. Download the template: code or barcode (or new product: names, category, retail price), batch no, expiry date, quantity, buying price.
2. Upload: every row is checked (product exists or can be created, expiry is a date, quantity > 0, price ≥ 0, no duplicate rows). The result
   is shown as a list of errors with row numbers; **nothing is saved while any row has an error**.
3. Import: one `Opening` receipt for all rows, in one transaction. Can be repeated for corrections, or use the form.

## 6. API (all `/api/v1`, routes in `ApiRoutes.cs`)

- Products: search (name ar/en, code, **barcode exact match first**), get, create, update (price change recorded), disable/enable.
- Categories: list, create, update, disable.
- Batches of a product (with expiry state), used by the product screen, POS and Slack.
- Stock receipts: create, list, get. Opening import: template download, validate, import.
- Adjustments: request, list (filter by status), approve, reject.
- Product movement card: `GET /products/{id}/movements?from&to`.
- Reports: stock list with value, expiring soon, low stock (Excel export on the desktop).
- Settings: get/update `expiry_warning_days`.

## 7. Permissions (new)

| Code | Allows |
|---|---|
| `inventory.view` | products, batches, quantities, retail prices, movement card |
| `inventory.costs.view` | buying prices, stock value, profit columns |
| `inventory.products.manage` | add/edit/disable products and categories, change retail price |
| `inventory.receipts.create` | stock receipts and the opening import |
| `inventory.adjustments.request` | request an adjustment |
| `inventory.adjustments.approve` | approve / reject adjustments (manager) |

The expiry warning setting uses `admin.settings`. Administrators have all of them.

## 8. Screens

- **Inventory** (left menu): tabs **Products** (search box, grid with total quantity and retail price, add/edit dialog, batches of the selected
  product with expiry colouring), **Stock receipts** (list + new receipt, keyboard-friendly line entry), **Adjustments** (requests, Approve /
  Reject for managers), **Movement card**, **Reports** (stock list with value, expiring soon, low stock; Excel export), **Import opening stock**.
- **Settings → Inventory** tab: expiry warning days.
- Arabic and English strings, right-to-left in Arabic.

Tests: batch matching and weighted cost; quantity never below zero (concurrent adjustment vs receipt); adjustment approval rules
(pending changes nothing, no self-approval, re-check at approval); expiry states at the warning boundary; import validation (all-or-nothing);
barcode/code uniqueness; disabled products hidden from new documents but kept in history.

## 9. Remaining points: my proposals (confirm or correct)

| # | Proposal |
|---|---|
| I1 | Product fields: code, barcode, Arabic name, English name, category, manufacturer, retail price, minimum stock, notes, active. No image for now. |
| I4 | Categories: **one level**. |
| I8 | Retail price changed by `inventory.products.manage`; **history kept** (old, new, who, when). |
| I10 | No extra medical fields for now (registration number, storage); they can be added later. |
| I11 | **One stock** for the whole shop (matches P13). |
| I13b | The person who requested an adjustment cannot approve it, except an administrator (so a one-admin shop is not blocked). |
| I14 | Stock counts (جرد): first version = an adjustment request with reason "count difference" per batch. A full count sheet (print, count, enter, compare) later if needed. |
| I15 | Stock never below zero for **any** operation. |
| I16 | Minimum quantity per product → **low-stock report** (and Notifications when that module exists). |
| I19 | Please send the current product list (Excel) if there is one, and the approximate number of products. |
| I20 | Reports now: stock list with value, movement card, expiring soon, low stock. Slow-moving items after POS exists (needs sales). |
| I21 | Permissions as in §7; tell us which roles get which. |
| I22 | ~~Never deleted once used~~ **Changed 2026-12-15:** administrators can delete **selected products with all their stock and history**, and **reset all inventory data** (numbering restarts), to clear test data. Guards: Administrator role, typed confirmation (`DELETE` / `حذف`), a successful backup in the last 15 minutes, audited. Once POS exists, products on a sale cannot be deleted. Disabling stays the normal way to retire a product. |
| I23 | Same product + batch number + expiry received at a different buying price → one batch with **weighted average cost** (§2). |
| I24 | Adjustment reasons: count difference, damaged, expired, lost, sample/gift, other (with note). |
