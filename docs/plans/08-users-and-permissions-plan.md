# Plan: Users & Permissions + Audit log (R12)

Status: **approved, implemented and tested by the client 2026-12-15** (proposals in §7 accepted)
(migration `AddUserDetailsAndDefaultRoles`; tests in `tests/MedicalTrading.Tests/Administration`).

Implementation notes:
- The ready-made roles are inserted by the migration's own SQL, only when no role with that name exists, so they are created once and
  afterwards belong to the administrator (later modules add their permissions to them the same way).
- The user editor gets the role names from `GET /users/role-options` (needs only `users.view`).
- Role and user-role changes are written to the audit log explicitly (old and new lists) and bump the record's version.

Why now: until this module exists only the admin account can sign in, so features that involve a second person (approving another
user's adjustment, being told a decision) cannot be tested. Every later module adds its permissions here.

## 1. Answers (2026-12-15)

| # | Answer |
|---|---|
| U1 | **Ready-made roles, editable:** the system comes with suggested roles; the admin can change their permissions and create new roles. |
| U2 | A forgotten password: **the admin sets the new password** and tells the user. |
| U3 | An employee who leaves is **deactivated, never deleted**: they cannot sign in, their open sessions end at once, and history still shows their name. Can be reactivated. |
| U4 | **Audit Log screen included.** |

## 2. What already exists (foundation)

Users (user name, full name, password hash, active, must-change-password, lockout after 5 wrong passwords), roles, role permissions,
the permission catalog in code, the Administrator role that always has every permission, permissions checked on every request
(changes apply within seconds), and the audit trail (`audit_logs`). Missing: the screens, the rules below, and the API to manage them.

## 3. Ready-made roles (created once by the migration; then the admin's to change)

| Role | Permissions now (each later module adds its own) |
|---|---|
| **Administrator** (system, cannot be changed or deleted) | everything, always |
| **Manager** (مدير) | inventory: view, see costs, manage products, receive stock, request and **approve** adjustments; rates: view and set; audit log |
| **Storekeeper** (أمين مخزن) | inventory: view, manage products, receive stock, **request** adjustments; rates: view |
| **Cashier** (كاشير) | inventory: view; rates: view (POS permissions come with POS) |
| **Accountant** (محاسب) | inventory: view, see costs; rates: view and set; audit log |

## 4. Rules

- **Users:** user name (unique, cannot be changed later), full name, one or more roles, active. Phone and notes optional (§7 U5).
- **Password set by the admin** (U2): same policy as everywhere (8+ characters, letters and digits). Setting it ends the user's open
  sessions and unlocks the account. Optional tick "must change it at next sign-in" (§7 U6).
- **Deactivate / reactivate** (U3); deactivating ends the user's sessions immediately.
- **Unlock** an account locked after wrong passwords.
- **Safety:** nobody can deactivate themselves or remove their own Administrator role; the **last active administrator** can never be
  deactivated or lose the role. The Administrator role cannot be edited, renamed or deleted.
- **Roles:** name (unique), description, permissions as **checkboxes grouped by module** in Arabic / English. A role can be deleted
  only when no user has it. Role and user changes apply on the next request (seconds), no sign-out needed.
- **Everything is audited** (who changed which user or role, old / new values; password values are never recorded).

## 5. Audit Log screen

Filters: date range (default: today), user, action (create, update, delete, sign-in, failed sign-in, password change, sensitive
operation), record type, free text. Newest first, 200 per page. Details of a row: the changed fields with **old → new** values.
Excel export of the filtered list. Permission `audit.view`.

## 6. Screens, API, permissions, tests

- **Users & Permissions** page (left menu, replaces the placeholder) with tabs **Users**, **Roles**, **Audit log**, each shown only
  with its permission: `users.view` / `users.manage`, `roles.view` / `roles.manage`, `audit.view` (all already in the catalog).
- API: users (list, get, create, update, set password, activate / deactivate, unlock), roles (list, get, create, update, delete),
  permission catalog (codes grouped by module), audit log (search, Excel on the desktop).
- Tests: last-administrator protection, self-protection, password policy and session end, deactivation ends sessions, role in use
  cannot be deleted, permission changes apply at once, the ready-made roles exist once, audit search filters.

## 7. My proposals (confirm or correct)

| # | Proposal |
|---|---|
| U5 | User fields: user name, full name, roles, active, plus optional phone and notes. |
| U6 | When the admin sets a password, a tick box "must change at next sign-in", **off by default** (your answer U2). |
| U7 | Signed-in users list ("who is using the system now") is **not** included now; can be added later. |
| U8 | Users are not limited to one PC (anyone can sign in on any client PC). |
| U9 | The ready-made roles' permissions as in §3; the admin can change them at any time. |
