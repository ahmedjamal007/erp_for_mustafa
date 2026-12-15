using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customers",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    code = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    mobile = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    phone2 = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    address = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    is_active = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    balance_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customers", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "customer_ledger_entries",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    customer_id = table.Column<long>(type: "bigint", nullable: false),
                    entry_type = table.Column<int>(type: "int", nullable: false),
                    source_id = table.Column<long>(type: "bigint", nullable: false),
                    document_number = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    entry_date_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    debit_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    credit_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    usd_amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    description = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    balance_after_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_ledger_entries", x => x.id);
                    table.CheckConstraint("ck_customer_ledger_one_side", "(debit_sdg > 0 AND credit_sdg = 0) OR (credit_sdg > 0 AND debit_sdg = 0)");
                    table.ForeignKey(
                        name: "fk_customer_ledger_entries_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.InsertData(
                table: "number_sequences",
                columns: new[] { "id", "name", "next_value" },
                values: new object[] { 4L, "Customer", 1L });

            migrationBuilder.CreateIndex(
                name: "ix_customer_ledger_entries_customer_id_entry_date_utc",
                table: "customer_ledger_entries",
                columns: new[] { "customer_id", "entry_date_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_ledger_entries_entry_type_source_id",
                table: "customer_ledger_entries",
                columns: new[] { "entry_type", "source_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customers_balance_sdg",
                table: "customers",
                column: "balance_sdg");

            migrationBuilder.CreateIndex(
                name: "ix_customers_code",
                table: "customers",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customers_mobile",
                table: "customers",
                column: "mobile");

            migrationBuilder.CreateIndex(
                name: "ix_customers_name",
                table: "customers",
                column: "name");

            // Plan 09 C6: customer permissions for the ready-made roles (added only where the role still exists).
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'customers.view' AS code UNION ALL SELECT 'customers.manage' UNION ALL SELECT 'customers.statement') p " +
                "WHERE r.normalized_name = 'MANAGER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'customers.view' AS code UNION ALL SELECT 'customers.manage') p " +
                "WHERE r.normalized_name = 'CASHIER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'customers.view' AS code UNION ALL SELECT 'customers.statement') p " +
                "WHERE r.normalized_name = 'ACCOUNTANT' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_ledger_entries");

            migrationBuilder.DropTable(
                name: "customers");

            migrationBuilder.DeleteData(
                table: "number_sequences",
                keyColumn: "id",
                keyValue: 4L);
        }
    }
}
