using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserDetailsAndDefaultRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "notes",
                table: "users",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone",
                table: "users",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true);

            // Ready-made roles (plan 08 §3): created once, only if no role has that name; afterwards they are the administrator's to change.
            migrationBuilder.Sql("INSERT INTO roles (name, normalized_name, description, is_system, created_at_utc, version) " +
                "SELECT 'Manager', 'MANAGER', 'مدير: المخزون كاملاً مع أسعار الشراء والموافقة على التسويات، سعر الصرف، سجل التدقيق.', 0, UTC_TIMESTAMP(6), 1 FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM roles WHERE normalized_name = 'MANAGER');");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) " +
                "SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'inventory.view' AS code UNION ALL SELECT 'inventory.costs.view' UNION ALL SELECT 'inventory.products.manage' UNION ALL SELECT 'inventory.receipts.create' UNION ALL SELECT 'inventory.adjustments.request' UNION ALL SELECT 'inventory.adjustments.approve' UNION ALL SELECT 'rates.view' UNION ALL SELECT 'rates.manage' UNION ALL SELECT 'audit.view') p " +
                "WHERE r.normalized_name = 'MANAGER' AND r.created_at_utc >= UTC_TIMESTAMP(6) - INTERVAL 1 MINUTE " +
                "AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO roles (name, normalized_name, description, is_system, created_at_utc, version) " +
                "SELECT 'Storekeeper', 'STOREKEEPER', 'أمين مخزن: الأصناف واستلام المخزون وطلب التسويات.', 0, UTC_TIMESTAMP(6), 1 FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM roles WHERE normalized_name = 'STOREKEEPER');");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) " +
                "SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'inventory.view' AS code UNION ALL SELECT 'inventory.products.manage' UNION ALL SELECT 'inventory.receipts.create' UNION ALL SELECT 'inventory.adjustments.request' UNION ALL SELECT 'rates.view') p " +
                "WHERE r.normalized_name = 'STOREKEEPER' AND r.created_at_utc >= UTC_TIMESTAMP(6) - INTERVAL 1 MINUTE " +
                "AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO roles (name, normalized_name, description, is_system, created_at_utc, version) " +
                "SELECT 'Cashier', 'CASHIER', 'كاشير: عرض المخزون وسعر الصرف (صلاحيات نقطة البيع تُضاف مع وحدة نقطة البيع).', 0, UTC_TIMESTAMP(6), 1 FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM roles WHERE normalized_name = 'CASHIER');");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) " +
                "SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'inventory.view' AS code UNION ALL SELECT 'rates.view') p " +
                "WHERE r.normalized_name = 'CASHIER' AND r.created_at_utc >= UTC_TIMESTAMP(6) - INTERVAL 1 MINUTE " +
                "AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO roles (name, normalized_name, description, is_system, created_at_utc, version) " +
                "SELECT 'Accountant', 'ACCOUNTANT', 'محاسب: عرض المخزون وأسعار الشراء، سعر الصرف، سجل التدقيق.', 0, UTC_TIMESTAMP(6), 1 FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM roles WHERE normalized_name = 'ACCOUNTANT');");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) " +
                "SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'inventory.view' AS code UNION ALL SELECT 'inventory.costs.view' UNION ALL SELECT 'rates.view' UNION ALL SELECT 'rates.manage' UNION ALL SELECT 'audit.view') p " +
                "WHERE r.normalized_name = 'ACCOUNTANT' AND r.created_at_utc >= UTC_TIMESTAMP(6) - INTERVAL 1 MINUTE " +
                "AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "notes",
                table: "users");

            migrationBuilder.DropColumn(
                name: "phone",
                table: "users");
        }
    }
}
