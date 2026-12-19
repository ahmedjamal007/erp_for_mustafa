namespace MedicalTrading.Contracts;

/// <summary>
/// Every API route lives here so server and clients can never disagree on a URL.
/// The "v1" prefix lets a future mobile client keep working while v2 evolves.
/// </summary>
public static class ApiRoutes
{
    public const string Base = "api/v1";

    public static class Auth
    {
        public const string Prefix = Base + "/auth";
        public const string Login = Prefix + "/login";
        public const string Me = Prefix + "/me";
        public const string ChangePassword = Prefix + "/change-password";
    }

    public static class Server
    {
        public const string Prefix = Base + "/system";
        public const string Info = Prefix + "/info";
    }

    /// <summary>The company profile printed on document headers (one per database).</summary>
    public static class Company
    {
        public const string Prefix = Base + "/company";
        public const string Logo = Prefix + "/logo";
    }

    /// <summary>SDG per 1 USD. GET Prefix = history (?from&amp;to&amp;page&amp;pageSize), POST Prefix = set a new rate.</summary>
    public static class ExchangeRates
    {
        public const string Prefix = Base + "/exchange-rates";
        public const string Current = Prefix + "/current";
    }

    /// <summary>Products and stock (plan 06). Templates contain {id}: build URLs with <see cref="WithId"/>.</summary>
    public static class Inventory
    {
        public const string Prefix = Base + "/inventory";
        public const string Categories = Prefix + "/categories";
        public const string Category = Categories + "/{id}";
        public const string Products = Prefix + "/products";
        public const string Product = Products + "/{id}";
        public const string ProductBatches = Product + "/batches";
        public const string ProductMovements = Product + "/movements";
        public const string ProductPriceHistory = Product + "/price-history";
        /// <summary>POST: delete the selected products with all their stock (administrators).</summary>
        public const string ProductsDelete = Products + "/delete";
        /// <summary>POST: delete all inventory data (administrators).</summary>
        public const string Reset = Prefix + "/reset";
        public const string Receipts = Prefix + "/receipts";
        public const string Receipt = Receipts + "/{id}";
        public const string Adjustments = Prefix + "/adjustments";
        public const string Adjustment = Adjustments + "/{id}";
        public const string AdjustmentApprove = Adjustment + "/approve";
        public const string AdjustmentReject = Adjustment + "/reject";
        public const string OpeningValidate = Prefix + "/opening-stock/validate";
        public const string OpeningImport = Prefix + "/opening-stock/import";
        public const string StockReport = Prefix + "/reports/stock";
        public const string ExpiringReport = Prefix + "/reports/expiring";
        public const string LowStockReport = Prefix + "/reports/low-stock";
        public const string Settings = Prefix + "/settings";
    }

    /// <summary>Point of sale (plan 10). Templates contain {id}: build URLs with <see cref="WithId"/>.</summary>
    public static class Sales
    {
        public const string Prefix = Base + "/sales";
        /// <summary>What the POS screen needs: accounts, banks, rate, the user's discount limit, the cash customer.</summary>
        public const string Options = Prefix + "/options";
        /// <summary>Customer autocomplete for the cashier (same result as the statement's lookup, but needs only sales.pos).</summary>
        public const string Customers = Prefix + "/customers";
        public const string Products = Prefix + "/products";
        public const string ProductBatches = Products + "/{id}/batches";
        public const string Drafts = Prefix + "/drafts";
        public const string Draft = Drafts + "/{id}";
        public const string ConfirmDraft = Draft + "/confirm";
        /// <summary>Plan 13: pending invoices (list), save a draft as pending, take a pending one back into your tabs.</summary>
        public const string PendingDrafts = Drafts + "/pending";
        public const string SavePending = Draft + "/pending";
        public const string TakePending = Draft + "/take";
        public const string Invoices = Prefix + "/invoices";
        /// <summary>Today's counts and totals (cash / credit), R20.</summary>
        public const string InvoicesToday = Invoices + "/today";
        /// <summary>Plan 14: sales returns. ReturnInvoice = an invoice opened for a return: ?no= invoice number.</summary>
        public const string Returns = Prefix + "/returns";
        public const string ReturnInvoice = Returns + "/invoice";
        public const string Return = Returns + "/{id}";
        /// <summary>GET = preview (not counted); POST = a real print (counted; later prints are copies).</summary>
        public const string ReturnPrint = Return + "/print";
        public const string Invoice = Invoices + "/{id}";
        public const string InvoicePrint = Invoice + "/print";
    }

    /// <summary>Cash box, bank accounts, banks and incoming cheques (plan 10 §2).</summary>
    public static class Treasury
    {
        public const string Prefix = Base + "/treasury";
        public const string CashBoxes = Prefix + "/cash-boxes";
        public const string CashBoxMovements = CashBoxes + "/{id}/movements";
        public const string BankAccounts = Prefix + "/bank-accounts";
        public const string BankAccount = BankAccounts + "/{id}";
        public const string BankAccountMovements = BankAccount + "/movements";
        public const string Banks = Prefix + "/banks";
        public const string Bank = Banks + "/{id}";
        public const string Cheques = Prefix + "/cheques";
        public const string ChequeClear = Cheques + "/{id}/clear";
        public const string ChequeBounce = Cheques + "/{id}/bounce";
        public const string OutgoingCheques = Prefix + "/outgoing-cheques";
        public const string OutgoingChequeClear = OutgoingCheques + "/{id}/clear";
        public const string OutgoingChequeBounce = OutgoingCheques + "/{id}/bounce";
    }

    /// <summary>Suppliers, purchase invoices, supplier payments (plan 11). Templates contain {id}: build URLs with <see cref="WithId"/>.</summary>
    public static class Suppliers
    {
        public const string Prefix = Base + "/suppliers";
        public const string Supplier = Prefix + "/{id}";
        public const string Statement = Supplier + "/statement";
        public const string UnpaidInvoices = Supplier + "/unpaid-invoices";
        /// <summary>Autocomplete: ?q= name, phone or code.</summary>
        public const string Lookup = Prefix + "/lookup";
        public const string Settings = Prefix + "/settings";
        public const string ImportValidate = Prefix + "/import/validate";
        public const string Import = Prefix + "/import";
        public const string Payments = Prefix + "/payments";
        public const string Payment = Payments + "/{id}";
        /// <summary>GET = preview (not counted); POST = a real print (counted; reprints are copies).</summary>
        public const string PaymentPrint = Payment + "/print";
        public const string PaymentOptions = Payments + "/options";
    }

    public static class Purchases
    {
        public const string Prefix = Base + "/purchases";
        public const string Invoices = Prefix + "/invoices";
        public const string Invoice = Invoices + "/{id}";
        public const string InvoiceCancel = Invoice + "/cancel";
        public const string InvoiceAttachments = Invoice + "/attachments";
        public const string Attachment = Prefix + "/attachments/{id}";
        /// <summary>Product search for the invoice lines: ?q= name, code or barcode.</summary>
        public const string Products = Prefix + "/products";
        /// <summary>The exchange rate in force on an invoice date: ?date=yyyy-MM-dd.</summary>
        public const string Rate = Prefix + "/rate";
    }

    /// <summary>Customers and their accounts (plan 09). Templates contain {id}: build URLs with <see cref="WithId"/>.</summary>
    public static class Customers
    {
        public const string Prefix = Base + "/customers";
        public const string Customer = Prefix + "/{id}";
        public const string Statement = Customer + "/statement";
        public const string NameCheck = Prefix + "/name-check";
        public const string ImportValidate = Prefix + "/import/validate";
        public const string Import = Prefix + "/import";
        public const string BalanceCheck = Prefix + "/balance-check";
        /// <summary>Autocomplete: ?q= name, phone or code.</summary>
        public const string Lookup = Prefix + "/lookup";
        public const string Overdue = Prefix + "/overdue";
        public const string Settings = Prefix + "/settings";
        /// <summary>Balance, pending cheques and open invoices of one customer (debt payment screen).</summary>
        public const string Debt = Customer + "/debt";
        public const string Payments = Prefix + "/payments";
        /// <summary>Customer autocomplete of the debt payment screen (customers.payments.receive).</summary>
        public const string PaymentLookup = Payments + "/lookup";
        public const string PaymentOptions = Payments + "/options";
        public const string Payment = Payments + "/{id}";
        /// <summary>GET = preview (not counted); POST = a real print (counted; reprints are copies).</summary>
        public const string PaymentPrint = Payment + "/print";
    }

    /// <summary>Users, roles and the audit log (plan 08). Templates contain {id}: build URLs with <see cref="WithId"/>.</summary>
    public static class Administration
    {
        public const string Users = Base + "/users";
        public const string User = Users + "/{id}";
        public const string UserPassword = User + "/password";
        public const string UserUnlock = User + "/unlock";
        /// <summary>Role names for the user editor (needs only users.view).</summary>
        public const string UserRoleOptions = Users + "/role-options";
        public const string Roles = Base + "/roles";
        public const string Role = Roles + "/{id}";
        public const string Audit = Base + "/audit";
        public const string AuditEntityTypes = Audit + "/entity-types";
    }

    /// <summary>Notifications of the current user (plan 07). GET Prefix = list (?unreadOnly&amp;take&amp;afterId).</summary>
    public static class Notifications
    {
        public const string Prefix = Base + "/notifications";
        public const string Summary = Prefix + "/summary";
        public const string Read = Prefix + "/{id}/read";
        public const string ReadAll = Prefix + "/read-all";

        /// <summary>SignalR hub: the server sends <see cref="ChangedEvent"/> when notifications change; clients then check.</summary>
        public const string Hub = "hubs/notifications";
        public const string ChangedEvent = "changed";
        /// <summary>Sent when the debt alert days change: open customer screens reload their alerts (plan 09 §8).</summary>
        public const string CustomerAlertsChangedEvent = "customer-alerts-changed";
        /// <summary>Payload: the ids of the products whose stock changed (empty = re-read everything).</summary>
        public const string StockChangedEvent = "stock-changed";
    }

    public static string WithId(string template, long id) =>
        template.Replace("{id}", id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>Database backup and restore (admin.backup). Changes are accepted only from the Main Computer.</summary>
    public static class Backup
    {
        public const string Prefix = Base + "/backup";
        public const string Status = Prefix + "/status";
        public const string Settings = Prefix + "/settings";
        public const string Run = Prefix + "/run";
        public const string Files = Prefix + "/files";
        public const string Restore = Prefix + "/restore";
        /// <summary>?count=N (newest first).</summary>
        public const string Log = Prefix + "/log";
    }

    public const string Health = "health";
}
