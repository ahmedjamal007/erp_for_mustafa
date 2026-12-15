# Architecture

## 1. Decisions and why

| Decision | Reason |
|---|---|
| **WPF** (not WinForms, MAUI, Avalonia) | Windows-only office PCs; WPF has the most mature data grid, printing (A4 invoices), right-to-left layout and keyboard handling. .NET 9+ ships a built-in Windows 11 **Fluent** theme, so there is no third-party UI dependency. |
| **Client → API → MySQL** (clients never connect to MySQL) | One place enforces permissions, validation and transactions; MySQL stays bound to `127.0.0.1` and its password never leaves the Main Computer; the same API later serves a mobile app or a Telegram bot. |
| **Modular monolith** (one API, one database, modules as folders) | A sale must update stock, the customer balance and the cash box in **one transaction**. Separate services or databases would make that hard. Module folders keep the code organized without distributed-system cost. |
| **EF Core + Oracle `MySql.EntityFrameworkCore`** | Code-first migrations keep every PC's schema in sync. Pomelo (the community provider) has no EF Core 10 release. |
| **.NET 10 LTS** | Supported until Nov 2028. |

### Product and deployment model

The software is a product sold to many client businesses. **Each client gets its own installation and its own MySQL
database** on its own Main Computer (LAN only). One database holds exactly one company, so there is no tenant/agency
column on business tables. Each client has one location for now. If branches are needed later, a migration adds a `branches` table
(with a default branch) and a `branch_id` on stock, cash and invoice tables.

## 2. Solution layout

```
MedicalTrading.slnx
├─ src/
│  ├─ MedicalTrading.Domain          Entities and business rules. No dependencies.
│  ├─ MedicalTrading.Contracts       DTOs, API routes, permission codes. Shared by API and every client.
│  ├─ MedicalTrading.Application     Use cases (services), abstractions, error types. Depends on Domain + Contracts.
│  ├─ MedicalTrading.Infrastructure  EF Core/MySQL, migrations, audit trail, password hashing, seeding.
│  ├─ MedicalTrading.Reporting       Excel export (ClosedXML); later PDF/A4 printing.
│  ├─ MedicalTrading.Api             ASP.NET Core host: controllers, JWT, permissions, errors, logging, health.
│  ├─ MedicalTrading.ApiClient       Typed HTTP client (desktop now; reusable by a Telegram bot service later).
│  └─ MedicalTrading.Desktop         WPF app: views, view models, localization. Talks only to ApiClient.
├─ tests/MedicalTrading.Tests        xUnit v3 unit tests.
├─ deploy/                           MySQL setup, API install, HTTPS certificate, backup/restore scripts.
└─ docs/
```

Dependency direction (arrows = "references"):

```
Desktop ─► ApiClient ─► Contracts ◄─ Application ◄─ Infrastructure
   │                                   │   ▲              ▲
   └─► Reporting ◄──── Api ────────────┘   └── Domain     │
                        └──────────────────────────────────┘
```

## 3. Module convention

Each business module uses the same folder name in every layer:

| Module | Folder |
|---|---|
| Inventory & products | `Inventory` |
| Suppliers & purchases | `Suppliers` |
| Point of sale | `Sales` |
| Customers & debts | `Customers` |
| Cash, cheques & bank accounts | `Treasury` |
| Users & permissions | `Identity` (foundation) / `Administration` |
| Reports & analytics | `Reports` |

For a module `X`: `Domain/X`, `Application/X`, `Infrastructure/Persistence/Configurations/X`,
`Api/Controllers/X`, `Desktop/Modules/X`, a nested class in `Contracts/Security/Permissions.cs`,
routes in `Contracts/ApiRoutes.cs`, DTOs in `Contracts/X`. Modules call each other only through
Application services, never through another module's tables directly.

## 4. Security

- **Passwords:** PBKDF2-SHA512, 100k iterations (ASP.NET Core Identity hasher). Policy: 8+ chars, letters and digits.
- **Lockout:** 5 wrong passwords lock the account for 15 minutes. Sign-in is rate-limited to 10 attempts/minute per PC.
- **Tokens:** signed JWT valid for one shift (12 h). It carries identity only. On **every request** the API checks
  that the user is still active and that the token's security stamp is current (30 s cache). Deactivating a user or changing
  a password therefore ends their sessions within seconds.
- **Permissions:** code-defined strings (`users.manage`, ...) granted to roles. Endpoints declare
  `[HasPermission(...)]`; every endpoint requires sign-in unless marked `[AllowAnonymous]`.
  The `Administrator` system role always has every permission. The desktop hides what the user cannot use,
  but the API enforces it.
- **Network:** MySQL listens on `127.0.0.1` only. The API port is opened in the firewall for Private/Domain networks only.
  HTTPS with a self-signed certificate, pinned on clients by thumbprint.
- **Secrets:** never in git. Development uses `dotnet user-secrets`; production uses `appsettings.Production.json`
  and `C:\MedicalTrading\Config`, readable only by Administrators and SYSTEM.

## 5. Data integrity and multi-user safety

- **Transactions:** `SaveChanges` is atomic. Multi-step operations (confirm invoice → deduct stock → post payment)
  use one explicit transaction, and rows that are checked then changed (stock balances, number sequences) are
  locked with `SELECT ... FOR UPDATE`, in a fixed order to avoid deadlocks.
- **Optimistic concurrency:** every `AuditableEntity` has a `Version`. If two users edit the same record, the second
  save gets HTTP 409 "modified by another user, reload" instead of overwriting.
- **Audit trail:** every insert/update/delete of an `AuditableEntity` writes an `audit_logs` row (who, when, which PC,
  old/new values), **in the same transaction** as the change. Sign-ins, failures and password changes are logged too.
  Properties marked `[NotAudited]` (password hash) are never written.
- **Soft delete:** records implementing `ISoftDeletable` are flagged, never physically removed, and hidden by a
  global filter, so financial history stays intact.
- **Conventions:** decimals `(18,4)` by default; all timestamps UTC; snake_case lower-case table/column names
  (portable between Windows and Linux MySQL); `utf8mb4` everywhere.

## 6. Errors and logging

- The API returns errors as RFC 7807 *problem details* (400 validation, 401, 403, 404, 409 conflict, 422 business rule, 500).
  The desktop shows the message; unexpected errors show a generic message and are logged in full.
- Logs: API → `C:\MedicalTrading\Logs\Api\api-YYYYMMDD.log` (90 days); desktop → `%LOCALAPPDATA%\MedicalTrading\logs` (30 days).
- `GET /health` reports API + database status; the desktop status bar shows connection state.

## 7. Future mobile / Telegram / Slack interface

The Slack integration (R9) is planned as the last phase: [plans/05-slack-integration-plan.md](plans/05-slack-integration-plan.md).
Modules built before it follow the constraints in that plan's §5 (shared print templates, everything behind API endpoints, idempotent changes).


Already in place: versioned routes (`/api/v1`), DTOs in a dependency-free `Contracts` library, token auth that works for any
client, permission checks on the server, and problem-details errors. A Telegram bot would run as a small service on the Main
Computer that uses `MedicalTrading.ApiClient`. A mobile app would call the same API (reachable from outside only through
a VPN or a reverse proxy, which we will decide later).

## 8. Moving to a dedicated server later

Install MySQL and the API on the new server, restore the latest backup, run `install-api.ps1`, and change the server
address on clients (Sign-in screen → Server settings). No code changes are needed.
