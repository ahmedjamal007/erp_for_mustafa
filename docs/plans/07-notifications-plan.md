# Plan: Notifications (R11)

Status: **approved 2026-12-15 (including the proposals in §8); implemented and **tested by the client 2026-12-15** (instant delivery confirmed)**
(migration `AddNotifications`; tests in `tests/MedicalTrading.Tests/Notifications`).

Implementation notes:
- Other modules raise notifications through `INotificationSink`, saved with their own SaveChanges (adjustments, exchange rates,
  backup, inventory deletion). New approval types are added to `NotificationService.ApprovalTypes`.
- The desktop checks for new notifications with its existing 30-second server check; the pop-up is a small app window in the
  screen corner and the taskbar button flashes when the app is not in front.
- An unwritable backup log also raises a backup-problem notification (see the bug fix in plan 01).
- **Instant delivery (client request after testing, 2026-12-15):** the 30-second check made notifications appear after up to ~40 s.
  The API now has a SignalR hub (`/hubs/notifications`, WebSocket, sign-in required). When notifications change, the server sends
  a content-free "changed" signal **after the database commit**; each desktop then reads its own notifications through the normal
  API (permissions unchanged). The connection reconnects by itself; the 30-second check stays as a safety net. The bell icon swings
  when something new arrives. This runs inside the API and does not affect the future Slack bot (a separate service, plan 05).

## 1. Requirement and answers (2026-12-15)

"Anything that requires an admin's approval notifies the admin" — plus:

| # | Answer |
|---|---|
| N1 | Approval notifications go to **every user who holds the approval permission** for the item (e.g. `inventory.adjustments.approve`), administrators included. A future "manager" role receives them by getting the permission, no code change. |
| N2 | Shown as a **bell with an unread count** in the top bar, a **Windows pop-up** when a new one arrives, and a **summary at sign-in** ("3 items wait for your approval. Open them now?"). |
| N3 | Also notify: the **requester when their request is approved / rejected**; **stock alerts** (low stock, expired / expiring batches); **backup failed or stopped**; **today's exchange rate not set**. |
| N4 | When one approver acts, the approval notification is **closed for everyone** (kept in history as "approved by X"). |

## 2. What notifies whom

| Event | Recipients | Opens | Closes when |
|---|---|---|---|
| Stock adjustment requested | `inventory.adjustments.approve` | Inventory → Adjustments, that adjustment | it is approved or rejected (by anyone) |
| Adjustment approved / rejected | the requester (not when they decided it themselves) | the adjustment | read |
| Low stock (daily) | `inventory.view` | Inventory → Reports → Low stock | the next day's alert replaces it |
| Expired / expiring batches (daily) | `inventory.view` | Inventory → Reports → Expiring | the next day's alert replaces it |
| Backup failed or automation stopped | `admin.backup` | Settings → Backup | the next backup succeeds |
| Today's exchange rate not set | `rates.manage` | Settings → Exchange rates | a rate is set today |
| *Later modules* (POS returns approval, cheques due, …) | their own permission | their item | their own rule |

The daily alerts are created once a day (at the API start and at the time in §8 N7) and only when there is something to report.

## 3. Design

- **One general Notifications module** (`Application/Notifications`): other modules call `Notify(...)` and `Close(...)` inside their
  own transaction, so a notification exists exactly when its cause was saved.
- **Text in the reader's language:** the server stores the notification **type and its values** (adjustment number, counts, …);
  the desktop builds the Arabic or English sentence. Switching language translates old notifications too.
- **Recipients decided when reading:** a notification targets either one user or a permission. A user sees those for them and those
  whose permission they hold **now**: give someone the permission and they see the pending items at once; remove it and they stop.
- **Read state per user**; approval notifications are "open" until their item is handled (N4).
- **No duplicates:** daily and state alerts carry a key (e.g. `LowStock:2026-12-15`, `BackupStopped`), so they are created once.

## 4. Tables

| Table | Columns |
|---|---|
| `notifications` | id, **type**, severity (Info / Warning / Critical), **values** (JSON), target_user_id *or* required_permission, entity_type + entity_id (what it opens), dedup_key (unique when set), created_at, **closed_at, closed_by_user_id, closed_note** |
| `notification_reads` | notification_id, user_id, read_at (primary key: notification + user) |

## 5. API (`/api/v1/notifications`, any signed-in user, filtered to what they may see)

- `GET /notifications?unreadOnly&take`: newest first.
- `GET /notifications/summary`: unread count, open approvals count, newest id (the desktop polls this every 30 s with the server check
  it already does, so no extra connection is needed).
- `POST /notifications/{id}/read`, `POST /notifications/read-all`.

## 6. Desktop

- **Bell** in the top bar with a red count. Click: a panel with the latest notifications (unread in bold, closed approvals greyed
  with "approved by X"), **Mark all as read**. Clicking a notification marks it read and opens its item.
- **Pop-up:** when the 30-second check finds new notifications, a small TAWKEELI pop-up appears in the corner of the screen for a few
  seconds (also when the app is minimised; the taskbar button flashes). Clicking it opens the item.
- **At sign-in:** if approvals are waiting: "You have N items waiting for your approval. Open them now?" (replaces nothing: the
  backup and rate prompts stay).
- Arabic and English texts for every type.

## 7. Tests

Recipients by permission (granted / removed later), per-user read state, closing for everyone, requester notified only when someone
else decided, daily alerts created once per day and only when needed, backup alert closed by the next successful backup, rate alert
closed by a new rate, notification saved in the same transaction as its cause (a failed request creates none).

## 8. My proposals (confirm or correct)

| # | Proposal |
|---|---|
| N5 | The pop-up is drawn by the app itself (not the Windows Action Center): it needs no Windows registration and looks the same on every PC. |
| N6 | Notifications are kept **180 days**; older read / closed ones are deleted automatically. Open approvals are never deleted. |
| N7 | Daily stock and rate checks run at **API start-up and at 09:00** (Main Computer time). |
| N8 | No sound with the pop-up (offices with several PCs); can be added later. |
| N9 | Slack (R9, last phase) will later be able to send the same notifications (plan 05, S16). |
