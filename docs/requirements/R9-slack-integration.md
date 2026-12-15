# R9 – Slack Integration (original text, received 2026-12-15)

Kept verbatim so the requirement is not lost with the conversation. Working plan: [../plans/05-slack-integration-plan.md](../plans/05-slack-integration-plan.md).

---

# Additional Instruction: Slack Integration

> ## ⚠️ Read First: Study This Plan and Add It as the LAST Phase
>
> 1. **Study this plan carefully** before doing anything else: the functions, security rules, architecture, and the screen designs in Section 7.
> 2. **Add it to the project plan as the last implementation phase** of the application.
> 3. **Do not start building it now.** Build it only after all other modules (POS, payments and cheques, customer balances and statements, backup, and the rest of the plan) are implemented and tested, because the Slack bot depends on all of them.
> 4. For now, reply with: your understanding of the plan, where it sits in the overall project plan, which existing features it depends on, and your questions (Section 8).

---

> Prepare the system to be used **through Slack**, so the owner and authorized staff can view reports and perform selected operations from Slack on their phone or computer.
> The Slack integration is a new **interface** to the existing system, not a new system. It must use the **same business logic, rules, and database** as the desktop application. Do not duplicate any business logic inside the Slack code.

---

## 1. Architecture

- Build a Slack app (bot) that connects to the existing system on the **main computer**.
- Use **Socket Mode**, so the system does not need a public URL or open inbound ports on the main computer.
- Run the Slack bot as a **background service** on the main computer, so it keeps working when the desktop application is closed, and starts automatically with the computer.
- The Slack layer only receives requests, checks permissions, calls the existing application services, and formats the reply. All calculations and rules stay in the existing service layer.
- Slack requires a quick acknowledgement of every request (within 3 seconds). Acknowledge immediately, then send the result when it is ready.
- If the database or a service is unavailable, reply with a clear message instead of failing silently.
- Use Slack's current file upload API (`files.getUploadURLExternal` + `files.completeUploadExternal`) to send PDF files.

### 1.1 How Users Interact

- **App Home tab:** a quick summary (today's net sales in SDG and USD, number of pending cheques, current exchange rate) and a main menu with buttons for every function in Section 4.
- **Slash commands** for quick access (Section 4 lists suggested commands).
- **Modals (forms)** for entering data: cheque decisions, exchange rate, supplier invoices, expenses.
- **Buttons and dropdowns** (Block Kit) for choices and confirmations.
- Messages and labels are in **Arabic**, with numbers formatted clearly (thousand separators, currency name: SDG / USD).

---

## 2. Settings Screen: Slack Integration Section

Add a **Slack Integration** section to the existing Settings screen (the same screen that holds the shop's name, phone numbers, and backup settings). It contains:

- Enable / disable the Slack integration.
- Connection settings: Slack app tokens. Store them encrypted; never store them in code or in plain text.
- Connection status: Connected / Disconnected, and the last activity time.
- **User mapping table:** link each Slack user to a system user. Only mapped users can use the bot.
- Only administrators can see or change this section.

---

## 3. Security Rules

These rules apply to every Slack function:

- **Only mapped users** can use the bot. Any other Slack user receives a "not authorized" message, and the attempt is recorded.
- Every function checks the **same permissions** as the desktop application for the mapped system user. A user cannot do in Slack what they are not allowed to do in the system.
- Financial data (sales, balances, account statements, bank statements) is sent **only in a direct message with the bot**, or as an ephemeral message visible only to the requesting user. Never post it in a public or shared channel.
- Every action that **changes data** (accepting or rejecting a cheque, updating the exchange rate, adding a supplier invoice, adding an expense) shows a **summary and a Confirm / Cancel step** before it is saved.
- Every data-changing action runs **exactly once**, even if the user clicks Confirm twice or Slack retries the request.
- Every action is recorded in the system's audit log with the source **Slack**, the Slack user, the system user, the action, and the date and time.

---

## 4. Slack Functions

### 4.1 Sales Report (كشف المبيعات)

Suggested command: `/sales`

- The user chooses the period: **Today / This Week / This Month**.
- The report shows:
  - Number of confirmed invoices.
  - Total sales before discount, total discounts, and net sales.
  - Total returns.
  - Net sales after returns.
  - Payments received by method: cash, bank transfer, cheques (pending and cleared).
  - Credit sales (amount added to customer debt).
- All amounts in **SDG and USD**.
- Only **confirmed** invoices count. Drafts are never included.
- Option: **Download as PDF**.

### 4.2 Cheques: View, Accept, and Reject (الشيكات)

Suggested command: `/cheques`

- Show incoming cheques, filtered by status (default: **Pending**). Each cheque shows: bank, cheque number, transaction number, amount (SDG and USD), cheque date, customer, and invoice number.
- Each pending cheque has two buttons:
  - **Accept (Cleared / تم الصرف):** opens a form with the clearing date (default today) and the **deposit bank account** dropdown (registered, active accounts only; default: the bank account most recently added to the system). On confirmation: the cheque becomes Cleared, the amount is deducted from the customer's balance, and added to the selected bank account.
  - **Reject (Bounced / شيك مرتجع):** opens a form with the bounce date (default today) and the reason. On confirmation: the cheque becomes Bounced; the customer's balance does not change.
- All rules from the Cheque Payment instruction apply exactly as in the desktop application (only Pending cheques can change status; one database transaction; once per cheque).

### 4.3 Add a Supplier Invoice (فاتورة مورد)

Suggested command: `/supplier-invoice`

The user can add a supplier invoice in one of two ways:

**A. Typing the invoice:**

- A form with: supplier (dropdown), supplier invoice number, invoice date, currency (SDG / USD), notes, and the items.
- Items are entered as **rows**, each row with three fields: **Product name**, **Quantity**, and **Unit price**. An **Add Item** button adds a new row (update the form view). Do not use a single free-text box for all items: mixing Arabic names and numbers on one line displays in a confusing order.
- The form has a switch at the top between **Type Invoice** and **Send PDF**.

**B. Sending the invoice as a PDF:**

- The user uploads the supplier's PDF invoice to the bot.
- The system extracts the supplier, invoice number, date, items, quantities, and prices from the PDF.

**In both cases:**

- Match every item to an existing product. Items that cannot be matched are clearly marked, and the user must choose the correct product or remove the line before saving.
- Show a full **preview** (supplier, items, quantities, prices, total in SDG and USD) with Confirm / Edit / Cancel.
- On confirmation, save the invoice using the **existing supplier / purchase invoice rules** of the system.
- When added from a PDF, attach the original PDF file to the saved invoice.

### 4.4 Update the Exchange Rate (سعر العملة)

Suggested command: `/rate`

- Show the current USD exchange rate, when it was last updated, and by whom.
- The user enters the new rate, sees a confirmation (old rate → new rate), and confirms.
- The new rate is saved through the existing Exchange Rate Management feature.
- Same rules as the system: only authorized users; the new rate never changes previously confirmed invoices or transactions.

### 4.5 Stock Lookup (معاينة المخزون)

Suggested command: `/stock <product name>`

- The user types a product name (Arabic or English) or barcode.
- If several products match, show a short list to choose from.
- For the selected product, show:
  - **Available quantity** (PCS).
  - **Retail price (سعر التجزئة)**.
  - **Wholesale price (سعر الجملة)**.
- Show disabled products as **Disabled**.
- This function is view-only.

### 4.6 Customers and Balances (العملاء)

Suggested command: `/customers` or `/customer <name or phone>`

- Search customers by name, phone number, or code.
- Show each customer with their **balance in SDG and USD**.
- Option to list customers with an outstanding balance, sorted from highest balance.
- For a selected customer, show a summary: balance, number of invoices, last invoice, last payment, and pending cheques.
- **Full account statement:** the user chooses a period (default: all dates) and receives the complete statement, with the same content and rules as the Customer Account Statement instruction.

### 4.7 Download Account Statement as PDF (to the phone)

- From any customer statement, the user can tap **Download PDF**.
- The bot generates the statement PDF with **the same layout as the printed statement** in the desktop application (shop header, customer information, transactions, balances in SDG and USD, Arabic words), and sends it as a file in the direct message.
- The file can be opened and saved directly from the Slack mobile app.
- File name example: `Statement_<CustomerCode>_<YYYY-MM-DD>.pdf`.

### 4.8 Bank Account Statement (كشف حساب بنكي)

Suggested command: `/bank`

- The user selects a company bank account and a period (Today / This Week / This Month / custom dates).
- The statement shows, in date order: date, transaction type (bank transfer received, cleared cheque, expense paid, etc.), reference, deposits, withdrawals, and running balance.
- Opening balance, totals, and closing balance.
- Option: **Download as PDF**, with the shop header.

### 4.9 Add an Expense (المنصرفات)

Suggested command: `/expense`

- A form with:
  - Expense category.
  - Amount and currency (SDG or USD; stored in both with the exchange rate used).
  - Date (default today).
  - Paid from: **Cash** or a **company bank account** (registered, active accounts only).
  - Description.
  - Optional attachment (photo or PDF of the receipt).
- Show a summary, then Confirm / Cancel.
- On confirmation, save the expense using the existing expense rules and reduce the cash or bank account balance, in one database transaction.

---

## 5. PDF Files

- All PDFs sent through Slack (sales report, customer statement, bank statement) must use the **same data and layout** as the desktop application's printed versions. Do not create a second design.
- Arabic text must be right-to-left and display correctly in the PDF.
- Send each PDF only in the requesting user's direct message.

---

## 6. Arabic Text and Numbers in Slack

- Slack does not support a right-to-left layout. Arabic text displays correctly, but message alignment stays left-to-right.
- Keep each message line short, with a clear label and a value, for example `صافي المبيعات: 12,450,000 ج.س`.
- Avoid mixing Arabic words, numbers, and symbols (`$`, `+`, `%`, `|`) in long lines, because their display order can flip. Prefer words: `زيادة 200 ج.س` instead of `+200`, and `5,000 ج.س للدولار` instead of `1 $ = 5,000`.
- Test every message on the Slack mobile app with real Arabic data.

---

## 7. Screen Designs (Initial Mockup)

An initial mockup of the bot screens was prepared. Build the bot to follow this flow and content. The exact look follows Slack's own components (Block Kit, modals).

| # | Screen | Content |
|---|---|---|
| 1 | **Home** | Summary cards: today's net sales (SDG and USD), pending cheques count, current exchange rate. Eight buttons: Sales Report, Cheques, Supplier Invoice, Exchange Rate, Stock, Customers and Statements, Bank Statement, Add Expense. A line listing the quick slash commands. |
| 2 | **Sales Report** | Period buttons (Today / This Week / This Month). Report card: confirmed invoices count, total before discount, discounts, returns, **net sales** (SDG and USD, highlighted), payments by method (cash, bank transfer, pending cheques, credit). **Download PDF** button. |
| 3 | **Cheques** | Cheque card: bank, cheque number, transaction number, amount (SDG and USD), cheque date, customer, invoice number, status badge. **Accept (Cleared)** and **Reject (Bounced)** buttons. Accept opens a form: clearing date (default today), deposit bank account (default: last bank account added), a note that the amount will be deducted from the customer and added to the account, **Cancel** / **Confirm Clearing**. |
| 4 | **Stock** | `/stock <name>` → list of matching products as buttons → product card: name, barcode, status, **available quantity** (highlighted), **retail price** and **wholesale price** side by side, "view only" note. |
| 5 | **Customer and Statement** | Customer card: name, code, phone, **balance** (SDG and USD, highlighted), invoices count, last invoice, pending cheques. Buttons: **Full Statement** and **Download PDF**. Latest movements list with running balance. The PDF statement arrives as a file attachment in the chat. |
| 6 | **Add Expense** | Form: category, amount + currency switch (with the equivalent in the other currency shown under it), date, paid from (Cash / Bank account), description, attach receipt (optional). **Cancel** / **Review and Confirm**. |
| 7 | **Supplier Invoice – Send PDF** | User sends the command with the PDF attached. The bot replies with a preview: supplier, invoice number, date, items (name, quantity, price, line total), total (SDG and USD). Unmatched items are highlighted with a **Choose Matching Product** button. **Confirm and Save** stays disabled until every item is matched, with a short note explaining why. **Edit** / **Cancel**. |
| 8 | **Supplier Invoice – Type** | Form: Type / Send PDF switch, supplier, supplier invoice number, date, currency, item rows (name, quantity, unit price), **Add Item**, notes. **Cancel** / **Preview Invoice** (opens the same preview as screen 7). |
| 9 | **Exchange Rate** | Card: current rate, last update date, time, and user, **Update Rate** button. Update form: new rate field, current vs new rate comparison, the change (amount and %), a note that the new rate applies only to future invoices and transactions, **Cancel** / **Confirm Update**. |

The **Bank Statement** screen follows the same pattern: choose account and period → statement card with opening balance, movements, closing balance → **Download PDF**.

---

## 8. Implementation Instructions

Before writing code:

1. Review the existing system: the service layer, permissions and roles, Settings screen, sales invoices, customers, incoming cheques, bank accounts, exchange rate, inventory, supplier invoices, and expenses.
2. Identify which of these features already exist in the system, and which are missing.
3. Design the Slack layer so it only calls existing services.
4. Present the proposed implementation plan before writing the code.

Do not make assumptions about unclear points. List them as questions in the plan, including at least:

- Does the system already have a **supplier / purchase invoice** feature? When a supplier invoice is added, should it increase stock and the supplier's balance immediately, or be saved for review in the desktop application first?
- Does the system already have an **expenses** feature with expense categories?
- Do products already have separate **retail and wholesale prices**?
- Supplier PDFs: are they usually text-based PDFs, or scanned images (which need OCR)?
- Which day does the **week** start on for the weekly sales report (Saturday, Sunday, or Monday)?
- Which roles may use each Slack function?
- The bot works only while the main computer is on and connected to the internet. Is this acceptable?

Build the integration in a clean, secure, modular, and maintainable way, fully integrated with the existing system.
