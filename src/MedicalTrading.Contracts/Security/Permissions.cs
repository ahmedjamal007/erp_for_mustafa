using System.Reflection;

namespace MedicalTrading.Contracts.Security;

/// <summary>
/// The catalog of permission codes. Codes are stable strings stored in the database
/// (RolePermissions table), so never rename one: add a new one and migrate.
///
/// Only the foundation permissions exist today. Each business module adds its own nested
/// class (Inventory, Suppliers, Sales, Customers, Treasury, Reports) when its requirements
/// are agreed.
/// </summary>
public static class Permissions
{
    public static class Users
    {
        public const string View = "users.view";
        public const string Manage = "users.manage";
    }

    public static class Roles
    {
        public const string View = "roles.view";
        public const string Manage = "roles.manage";
    }

    public static class Audit
    {
        public const string View = "audit.view";
    }

    public static class Administration
    {
        public const string Settings = "admin.settings";
        public const string Backup = "admin.backup";
    }

    /// <summary>Products, batches and stock (plan 06 §7).</summary>
    public static class Inventory
    {
        public const string View = "inventory.view";
        /// <summary>Buying prices, stock value and profit columns.</summary>
        public const string CostsView = "inventory.costs.view";
        public const string ProductsManage = "inventory.products.manage";
        public const string ReceiptsCreate = "inventory.receipts.create";
        public const string AdjustmentsRequest = "inventory.adjustments.request";
        public const string AdjustmentsApprove = "inventory.adjustments.approve";
    }

    /// <summary>Customers and their accounts (plan 09).</summary>
    public static class Customers
    {
        public const string View = "customers.view";
        public const string Manage = "customers.manage";
        public const string Statement = "customers.statement";
    }

    /// <summary>
    /// SDG/USD exchange rates. The rate in effect now is readable by every signed-in user
    /// (status bar, sales); these codes guard the history and setting a new rate.
    /// </summary>
    /// <summary>Point of sale (plan 10).</summary>
    public static class Sales
    {
        public const string Pos = "sales.pos";
        public const string Discount = "sales.discount";
        public const string ChangePrice = "sales.change-price";
        public const string Bonus = "sales.bonus";
        public const string ViewAll = "sales.invoices.view-all";
        public const string Reprint = "sales.reprint";
    }

    /// <summary>Cash box, company bank accounts, banks list and incoming cheques (plan 10 §2).</summary>
    public static class Treasury
    {
        public const string View = "treasury.view";
        public const string Manage = "treasury.manage";
        public const string BanksManage = "banks.manage";
        public const string ChequesView = "cheques.view";
    }

    public static class Rates
    {
        public const string View = "rates.view";
        public const string Manage = "rates.manage";
    }

    /// <summary>The codes grouped by module (the nested class names above), for permission checkboxes.</summary>
    public static IReadOnlyList<PermissionGroup> Groups { get; } = typeof(Permissions)
        .GetNestedTypes(BindingFlags.Public | BindingFlags.Static)
        .Select(t => new PermissionGroup(t.Name, [.. t.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)]))
        .ToArray();

    /// <summary>Every permission code defined above (discovered by reflection).</summary>
    public static IReadOnlyList<string> All { get; } = typeof(Permissions)
        .GetNestedTypes(BindingFlags.Public | BindingFlags.Static)
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();
}

/// <param name="Name">The module, e.g. "Inventory" (UI text key: PermGroup.{Name}).</param>
public sealed record PermissionGroup(string Name, IReadOnlyList<string> Codes);
