# Plan: Settings (Company profile) and Exchange rates (build step 1)

Status: **approved 2026-12-15 (including the "today's rate not set" warning); implemented 2026-12-15, awaiting review**
(migration `AddSettingsCompanyAndExchangeRates`; tests in `tests/MedicalTrading.Tests/Settings`).

Implementation notes (decided during build, beyond the plan):
- The current rate (`GET /exchange-rates/current`) is readable by every signed-in user, so `rates.view` is needed only for the history.
- `DELETE /company/logo` was added so an administrator can remove the logo.
- Settings is a page in the main window (left navigation), not a separate window, like every other module.

## 0. Product model (confirmed 2026-12-15)

- The application is a **product sold to many client businesses** (agents/agencies, e.g. medical trading companies).
- **Each client has its own installation and its own database**, on the client's own Main Computer, used over their LAN
  (the architecture already built). There is no shared cloud server.
- **One database = one client company.** There is no agency/tenant column on business tables, and users are not linked to agencies.
- **One location per client for now.** Branches (separate stock/cash inside one client) may come later. They are *not* built now;
  if needed later, a migration adds a `branches` table with a default branch and a `branch_id` on stock, cash and invoice tables.

Why this module first: every later module needs the company details (invoice header, reports) and **the current SDG/USD rate**.
Settings also hosts the Backup feature (R5, build step 2).

## 1. Company profile (one record per database)

The details of the client company, printed on invoices and reports.

Fields agreed with the client (2026-12-15): **company name, phones, logo, additional data, locations**.

| Field | Notes |
|---|---|
| Company name | required, up to 200 chars |
| Phones | **list** (number + optional label such as "Sales"), at least one; all printed on the invoice header |
| Logo | optional PNG/JPG, max 1 MB, stored in the database (so it is included in backups) |
| Locations | **list** of addresses (label + address text, e.g. "Main store: Khartoum, …"), printed on the header. These are addresses only, not branches with their own stock |
| Additional data | free multi-line text printed under the header (e.g. licence no., tax no., email) |

Proposed tables: `company_profile` (single row: name, logo bytes + content type, additional data), `company_phones`
(phone, label, sort_order), `company_locations` (label, address, sort_order). All `AuditableEntity`; changes are audited
(the logo bytes are `[NotAudited]`; the audit records only that the logo changed).
**Only administrators edit it** (existing `admin.settings` permission). Every signed-in user can read it (needed for printing).

## 2. Exchange rates (SDG per 1 USD)

| Field | Notes |
|---|---|
| Rate | decimal, SDG per 1 USD (e.g. 5,000) |
| Effective from | UTC timestamp; the current rate is the latest one in effect |
| Entered by, entered at | from the audit fields |
| Notes | optional (e.g. "bank rate") |

- Rates are **never edited or deleted**: a new rate creates a new row, so history is exact, and old invoices keep their own frozen rate.
- Table `exchange_rates`.
- Screen: current rate in large type, "Set new rate" (permission `rates.manage`), history grid with who/when, filter by date, Excel export.
- The status bar shows the current rate to every user.
- **The rate changes daily** (client, 2026-12-15). Proposed: if no rate has been entered today, the status bar shows a warning
  ("today's rate not set") and users with `rates.manage` get a prompt at sign-in. Sales are **not** blocked; they use the latest rate.
- Who sets it: administrators (`rates.manage` is granted to the Administrator role; it can be granted to other roles later).

## 3. Settings screen

One Settings window with tabs, each guarded by a permission:

1. **Company**: name, logo, phones, locations and additional data, with a live preview of the invoice header (§1).
2. **Exchange rates** (§2).
3. **Backup** (R5): added in build step 2, using plan 01.

## 4. Permissions (new)

| Code | Meaning |
|---|---|
| `rates.view` | see rates and history (proposed: every signed-in user) |
| `rates.manage` | set a new exchange rate |

## 5. API (routes in `ApiRoutes.cs`, all `/api/v1`)

- `GET /company` (any signed-in user; needed for printing), `PUT /company` (`admin.settings`), `GET/PUT /company/logo`
- `GET /exchange-rates/current`, `GET /exchange-rates?from&to`, `POST /exchange-rates`

Tests: profile validation (name required, at least one phone, logo type/size), single-row rule, current-rate selection
at boundary times, rate > 0, history is append-only.

## 6. Answers received (2026-12-15)

- **S1:** header = company name, phones, logo, additional data, locations (§1).
- **S2:** administrators edit the company profile.
- **X2:** the rate changes daily; administrators set it.
- **X3:** not answered; the "today's rate not set" warning in §2 is a proposal, to confirm with the plan approval.
