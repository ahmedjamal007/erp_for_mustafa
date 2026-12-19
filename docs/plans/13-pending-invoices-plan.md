# Plan 13: Pending invoices in the POS (R19)

Status: **approved 2026-12-19** (all proposed answers to Q1–Q7 accepted). Built after step 12d, before step 12e (purchases).
Requirement: R19 in [REQUIREMENTS-LOG.md](../REQUIREMENTS-LOG.md).

## 0. What the code does today (checked 2026-12-19)

| Item | Today |
|---|---|
| Open invoices | Each POS tab is a **draft** (`pos_drafts`, plan 10 P11), autosaved on the server. It has **no** stock, money, debt or report effect until Confirm. A user sees only their own drafts (an administrator can list all). Drafts survive a restart: the POS reopens them as tabs. |
| Stock | Drafts **do not reserve** stock. Stock is checked live and deducted only on Confirm. |
| Rate | Confirm uses **the rate in force at that moment**, not the rate when the draft was typed. |
| Prices | A line whose price was not typed by hand takes the product's **current** price at Confirm. A typed price stays. |
| Backup time | One daily time in the backup settings (default 20:00, Main Computer time). |
| Notifications | Built in plan 07: kept on the server, sent to everyone holding a permission, shown as a pop-up (checked every 30 s) and in the bell. Clicking one can open a screen. |

So "pending" mostly needs a **status on the draft**, a **new tab**, and **two notifications**. Nothing about money, stock or reports changes.

## 1. Proposal

**Save Invoice**
- A **"Save invoice" (حفظ الفاتورة)** button above **Confirm** in the POS.
- It marks the draft **pending**: its tab closes and it appears in the new tab **"Pending invoices" (الفواتير المعلقة)** on the Sales page.
- Needs a customer and at least one item (Q3). Payment rows already typed are kept but not posted (Q2).

**Pending invoices tab** (POS users only)
- List: number, customer, items, total (at today's prices), saved by, saved at, age ("today" / "yesterday" / "3 days").
- Each row has three actions:
  - **Edit**: the invoice opens as a normal POS tab of that user, where items, quantities and payments can be changed. While it is open
    it leaves the list, so two people cannot change it at once. **Save invoice** puts it back; **Confirm** posts it.
  - **Confirm**: the same, and Confirm is pressed at once (usual checks and question, at the rate in force now).
  - **Delete**: asks first.
- No effect on customer debt, cash boxes, stock or sales reports until confirmed (as all drafts today).

**Before closing time**
- Closing time = the backup time in Settings → Backup. At **backup time − 2 hours**, if there are pending invoices, everyone with the POS permission gets a pop-up: *"You have X pending invoices. Click to review them before closing."* Clicking it opens the Pending tab.
- The notification closes by itself when no pending invoice is left. Once a day; a changed backup time is picked up within the hour.

**Next day**
- Pending invoices are never deleted automatically. They stay in the tab.
- The first time the system starts on a new day, POS users get: *"X invoices from yesterday have not been confirmed yet."* (it counts every pending invoice saved before today, Q6). It shows as a pop-up when they log in and stays in the bell until handled.

## 2. Questions

**Q1. Who sees pending invoices?** Proposal: **every POS user sees and can act on all pending invoices**, because the end-of-day review may be done by whoever closes. The list shows who saved each one, and the confirmed invoice records who confirmed it. The other choice: each cashier sees only their own (administrators see all).

**Q2. Payments on a pending invoice.** Proposal: payment rows typed before **Save** are kept as typed and posted only at Confirm (USD at the rate in force then). The other choice: Save clears them, so a pending invoice is always unpaid.

**Q3. What Save needs.** Proposal: a customer and at least one item. Missing details (cheque numbers, etc.) are checked only at Confirm.

**Q4. Prices at Confirm.** Proposal: as today. A line without a typed price takes the product's price **at Confirm**; a typed price stays. Is that right for an invoice saved yesterday?

**Q5. No backup time set.** The backup time always has a value (default 20:00) even if the backup folder is not chosen yet. Proposal: use it anyway (reminder at 18:00 by default).

**Q6. "From yesterday".** Proposal: the morning message counts **all** pending invoices from before today (yesterday and older), and the text says *"from before today"* when some are older than yesterday. Is that right, or count only yesterday's?

**Q7. Open tabs that were never saved.** POS tabs that the cashier did not Save stay as they are today (they reopen for that cashier; no notification). Should they also count in the evening reminder?

## 3. Build (after approval)

- **Data**: `pos_drafts.pending_at_utc`, `pending_by_user_id` (null = normal tab). Migration `AddPendingInvoices`. No other table changes.
- **Logic** (Application/Sales): `SavePendingAsync(id)` (checks Q3), `GetPendingAsync()`, `ReopenPendingAsync(id)` (pending invoices move between users if Q1 = shared), and Confirm / Delete as today. The draft list for tabs excludes pending drafts.
- **Notifications**: types `PendingInvoicesBeforeClosing` and `PendingInvoicesFromYesterday` (permission `sales.pos`, deduplicated per day, closed when nothing is pending). The scheduler checks hourly and at start-up. It reads the backup time through the backup settings.
- **API / ApiClient**: routes under `/sales/drafts/pending`.
- **Desktop**: "Save invoice" button; new tab `PendingInvoicesViewModel` / view; clicking either notification opens it; strings in Arabic and English.
- **Tests**: save → leaves tabs, no stock / debt / cash / report effect; confirm a pending invoice at a newer rate; delete; reminder at backup − 2 h (fake clock) with the right count, once a day, closed when none left; next-day message; permissions (Q1).
- **Video**: a POS feature needs a Remotion video (docs/FEATURE-VIDEOS.md). Like the other POS videos, it is made after the client tests the POS (plan 10 S6).

## 4. Built (2026-12-19)

- **Data**: `pos_drafts.pending_at_utc`, `pending_by_user_id` (+ index, FK to users). Migration `AddPendingInvoices`.
- **Server** (`SalesService`): `SavePendingAsync` (customer + an item, else a validation error; a repeated click is ignored), `GetPendingAsync`
  (all users, oldest first, total at today's prices), `TakePendingAsync` (row-locked: a second click or a second PC gets *"Another user has
  already opened this invoice."*). A pending draft cannot be saved or confirmed in place. Any POS user may read or delete a pending draft;
  another user's open tab stays private. The POS tab list leaves pending drafts out. Routes: `GET /sales/drafts/pending`,
  `POST /sales/drafts/{id}/pending`, `POST /sales/drafts/{id}/take`; deleting uses the existing `DELETE /sales/drafts/{id}`.
- **Reminders** (`PendingInvoiceAlerts`, run by the notification scheduler at start-up, at least hourly and exactly at backup − 2 h):
  `PendingInvoicesBeforeClosing` (from backup − 2 h until the backup time, once per closing, count of all pending) and
  `PendingInvoicesFromYesterday` (once a day at the first run of the day, counts invoices saved before today; the text says "before today"
  when some are older than yesterday; it replaces the evening reminder). Both go to `sales.pos` and close by themselves when nothing (or nothing
  old) is left, at once when an invoice is taken or deleted.
- **Desktop**: "Save invoice" (حفظ الفاتورة) above Confirm, disabled like Confirm while a payment has no currency. Missing customer / items
  outline the boxes in red with *"Choose the customer and add at least one item before saving the invoice."* The tab closes; if it was the last, a new empty one opens.
  New Sales tab **"Pending invoices (n)"**: customer, items, total, saved by, saved at, waiting (Today / Yesterday / n days; older rows in red);
  Edit (or double-click), Confirm, Delete (asks first), Refresh. Clicking either notification opens it. **At sign-in**, a POS user with
  invoices from before today is asked *"X invoices from yesterday have not been confirmed yet. Review them now?"* (Yes opens the tab).
- **Tests** (`PendingInvoiceTests`, 8): no stock / debt / cash / invoice effect; no edit or confirm in place; customer + item required;
  another user takes it once and confirms it at the newer rate; delete rules; reminder at backup − 2 h once, follows a changed backup time;
  no reminder when nothing is pending, closed when the last is taken; next-day message counts only invoices from before today, replaces the
  evening one, closes when they are handled; "older" flag.
- **Not checked by tests**: the desktop screens; the scheduler's wake-up timing (the alert logic itself is tested with a fake clock).
- **Note**: a taken invoice is an ordinary tab, so closing that tab deletes it (after the usual question). Use **Save invoice** to put it back.
