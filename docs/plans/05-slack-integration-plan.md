# Plan: Slack integration (R9), the LAST phase

Status: **recorded 2026-12-15; not started by instruction**. Built only after every other module is implemented and tested.
Original requirement: [../requirements/R9-slack-integration.md](../requirements/R9-slack-integration.md). Questions in §7.

## 1. Understanding

Slack becomes a **second interface** to the same system, next to the desktop app. It adds no business logic of its own:
it receives a request, identifies the system user behind the Slack user, lets the system check that user's permissions,
calls the existing operation, and formats the answer for Slack (Arabic, short label: value lines, SDG and USD).

- **Connection:** a Slack app in **Socket Mode** (an outgoing connection from the Main Computer; no public URL, no open inbound port).
- **Runs** as a Windows service on the Main Computer, starts with the computer, and keeps working when no desktop app is open.
- **Surfaces:** App Home (summary + 8 buttons), slash commands, modals for data entry, buttons/dropdowns for choices.
- **Nine functions:** sales report, cheques (view, clear, bounce), supplier invoice (typed or from PDF), exchange rate, stock lookup,
  customers and balances with statement, statement PDF, bank account statement, expenses.
- **Security:** only mapped users; the same permissions as the desktop app; financial data only in a DM or an ephemeral reply;
  every change goes through summary then Confirm/Cancel, runs **exactly once**, and is audited with source = Slack.
- **PDFs:** the **same layout** as the desktop's printed documents (one design, not two), sent only by DM.
- **Settings:** a Slack Integration section in Settings (admins only): enable, encrypted tokens, connection status, user mapping.

## 2. Place in the project plan

| Step | Module | State |
|---|---|---|
| 1 | Settings (company profile) + Exchange rates | ✅ built (plan 03) |
| 2 | Automatic backup | ✅ built, awaiting review (plan 01) |
| 3 | Products & Inventory | planned |
| 4 | Customers (R6, R8) | planned (plan 04) |
| 5 | Treasury: cash box, bank accounts (R2), cheques (R7b), debt payments | planned (plan 04) |
| 6 | POS (R4) | planned (plan 02) |
| 7 | **Suppliers & purchases** | **no requirements yet** (needed by R9 §4.3) |
| 8 | **Expenses** | **no requirements yet** (needed by R9 §4.9) |
| 9 | Reports | no requirements yet (R9 §4.1 sales report, §4.8 bank statement) |
| 10 | **Slack integration (R9)** | **last**: this plan |

## 3. Dependencies: what each Slack function needs

| R9 function | Needs (module) | Exists today? |
|---|---|---|
| Home summary | sales summary for today (POS/Reports), pending cheques count (Treasury), current rate | rate ✅; others ❌ |
| 4.1 Sales report + PDF | confirmed invoices, discounts, returns, payments by method, credit part (POS); report print template | ❌ |
| 4.2 Cheques clear / bounce | incoming cheques, clear/bounce operations, active bank accounts (Treasury, plan 04 §2) | ❌ (planned) |
| 4.3 Supplier invoice | suppliers, purchase invoices and their rules (stock increase, supplier balance), product matching, attachments | ❌ (**no requirements**) |
| 4.4 Exchange rate | current rate with who/when, set new rate, `rates.manage` | ✅ (plan 03) |
| 4.5 Stock lookup | product search by Arabic/English name or barcode, stock balance, **retail and wholesale price**, disabled flag | ❌ (POS plan has only one selling price) |
| 4.6 Customers and balances | customer search, balances SDG/USD, ledger summary, statement (plan 04 §5) | ❌ (planned) |
| 4.7 Statement PDF | statement print model + template producing a PDF | ❌ (planned) |
| 4.8 Bank statement + PDF | bank transactions with running balance (R2; the message was cut off there, M1) | ❌ |
| 4.9 Expenses | expense categories, expense rules, cash/bank deduction, attachments | ❌ (**no requirements**) |
| Settings section | Settings screen with tabs | ✅ (Company, Exchange rates, Backup) |
| Audit with source Slack | audit trail | ✅, needs a **Source** column (Desktop / Slack / System) |
| Permissions per function | permission catalog | ✅ mechanism; codes added by each module |

## 4. Proposed architecture (to confirm when this phase starts)

**Recommended: the bot is a separate Windows service that calls the existing API**, exactly as ARCHITECTURE.md §7 foresaw for a bot.

```
Slack (cloud) ◄──WebSocket (outgoing)── MedicalTrading.SlackBot (Windows service, Main Computer)
                                                 │  MedicalTrading.ApiClient (HTTP, loopback)
                                                 ▼
                                      MedicalTrading.Api ─► Application ─► MySQL
```

- **Why through the API:** today permissions are enforced on the API endpoints. Going through the API means Slack gets **exactly** the
  same permission checks, validation, transactions and errors as the desktop, with no copy of any rule. The bot needs no database password.
- **Acting as the mapped user:** the bot has its own service credential (stored encrypted on the Main Computer). A loopback-only endpoint
  issues it a short-lived token **for a mapped system user**, marked `source = slack` and carrying the Slack user id. The API then
  checks that user's permissions as usual, and the audit trail records Slack, the Slack user and the system user.
- **Exactly once:** every data-changing request from the bot carries an idempotency key (the Slack interaction id). The API stores it with
  the result, so a second click or a Slack retry returns the first result instead of saving twice.
- **3-second rule:** the bot acknowledges immediately, then posts the result (or updates the modal) when the API answers.
- **Unavailable system:** API or database down → a clear Arabic message ("النظام غير متاح حالياً ..."), never silence.
- **Tokens:** entered in Settings → Slack (admins), stored encrypted with Windows DPAPI (machine scope) on the Main Computer. A backup
  restored on another computer therefore needs the tokens entered again (by design: they cannot be read off a stolen backup).
- **PDFs:** rendered by the shared print templates in `MedicalTrading.Reporting` from the API's print models, uploaded with
  `files.getUploadURLExternal` + `files.completeUploadExternal`, shared only in the user's DM.

Alternative: host the bot inside the API process and call Application services directly. Simpler deployment, but the Slack layer would have
to repeat the permission checks that live on the API endpoints today, which R9 forbids in spirit. Not recommended.

## 5. Constraints on the modules built before Slack (applied from now on)

So that Slack can be added later without rework, every module from step 3 on follows these rules:

1. **Every printed document** (invoice, receipt, statement, sales report, bank statement) = a print model built by the API + a template in
   `MedicalTrading.Reporting` that produces the PDF. The desktop previews and prints that same output; Slack sends it. One design.
2. **Every operation** exists as an API endpoint protected by a permission code. Nothing important happens only inside the desktop app.
3. **Data-changing endpoints are safe to repeat:** natural guards (e.g. a cheque can leave Pending only once) plus an idempotency key on
   creations (supplier invoice, expense, payment). This also protects the desktop against double clicks.
4. **Report queries** (today's sales summary, bank statement, customers with balance) are API endpoints returning DTOs, used by the desktop
   reports and later by Slack.
5. **Product search** by Arabic/English name, code and barcode is one API endpoint (POS needs it too).
6. Audit entries will get a **Source** (Desktop / Slack / System); added with the first module that needs it, at the latest in this phase.

## 6. Slack-specific design notes

- Messages in Arabic, one `label: value` per line, amounts as `12,450,000 ج.س` and `2,490 دولار`; words instead of `+`, `$`, `%`, `|` (R9 §6).
- A slash command used in a channel answers **ephemerally**; documents and PDFs go to the DM only.
- Every modal ends with a summary and **Confirm / Cancel**; Confirm stays disabled while something is invalid (e.g. unmatched supplier items).
- Not-authorized attempts are answered politely and written to the audit trail (Slack user id, command, time).
- Test plan includes the Slack **mobile** app with real Arabic data.

## 7. Questions

Answers to the questions R9 asked us to raise:

| # | Question | What exists today / my recommendation |
|---|---|---|
| S1 | **Supplier / purchase invoices:** should a supplier invoice from Slack increase stock and the supplier balance immediately, or be saved for review in the desktop app first? | The Suppliers & purchases module **does not exist and has no requirements yet**. Its own requirements are needed first (step 7). Recommendation: from Slack, save as **"pending review"**, confirmed in the desktop app. |
| S2 | **Expenses:** is there an expenses feature with categories? | **No.** R2 mentions bank withdrawals but there is no Expenses requirement. Needed: categories (fixed list or editable?), who may add, approval, attachments. |
| S3 | **Retail and wholesale prices:** separate prices per product? | **Answered 2026-12-15 (plan 06, I6):** "wholesale price" = the **buying price (cost)**, kept for profit; the **retail price** is the selling price. In `/stock`, show the cost only to users allowed to see costs. |
| S4 | **Supplier PDFs:** text-based or scanned images? How many suppliers / invoice layouts? | Reliable extraction from arbitrary layouts is hard. Options: (a) per-supplier templates for text PDFs, (b) OCR / an AI extraction service (the invoice would be sent to an outside service, with a cost), (c) type the items, with the PDF attached for reference. Please send a few sample PDFs. |
| S5 | **Week start** for the weekly sales report: Saturday, Sunday or Monday? | |
| S6 | **Roles per Slack function:** which roles may use each of the nine functions? | Recommendation: no separate Slack permissions; the existing permission of each operation decides (one extra `slack.use` permission to allow Slack at all). |
| S7 | The bot works only while the **Main Computer is on and connected to the internet**. Acceptable? | So far the system is LAN-only; this adds an **outgoing** connection to Slack (no inbound port). |

Additional questions:

| # | Question |
|---|---|
| S8 | **Data leaving the premises:** sales, balances, customer names and statement PDFs will be stored on Slack's servers and on users' phones. Does the client accept this? |
| S9 | Does the client already have a **Slack workspace**? Who can install a Slack app there (workspace admin)? Which Slack plan (affects message history)? |
| S10 | **USD amounts** in the sales report: the sum of each invoice's own USD amount (at its own rate, like the customer balances in R8), or today's SDG total converted at today's rate? Recommendation: each invoice's own rate. |
| S11 | "**Bank transfer**" in the sales report: is this the POS payment method "Bank Account" (R2)? |
| S12 | **Attachments** (supplier PDFs, expense receipts): stored in the database (included in backups, the database grows) or in a folder on the Main Computer? Maximum size? |
| S13 | Supplier items that match no product: only choose an existing product or remove the line (as R9 says), never create a new product from Slack? |
| S14 | An **expense paid in USD** from an SDG cash box or bank account: converted at the current rate (like POS P4)? |
| S15 | One Slack user ↔ one system user, or may one system user be linked to several Slack accounts? |
| S16 | Any **notifications from the bot** wanted (not in R9): e.g. daily sales summary at closing, backup failure, today's rate not set? |
| S17 | The remaining text of R2 (bank accounts, cut off after "Individual bank account statements", question M1) is needed for the bank statement (§4.8). |
