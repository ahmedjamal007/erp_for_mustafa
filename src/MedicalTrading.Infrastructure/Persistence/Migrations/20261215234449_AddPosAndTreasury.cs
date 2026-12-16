using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPosAndTreasury : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "max_discount_percent",
                table: "roles",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "is_cash_customer",
                table: "customers",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "bank_accounts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    bank_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    account_holder = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    account_number = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    branch = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    currency = table.Column<int>(type: "int", nullable: false),
                    opening_balance = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    balance = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    is_active = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_accounts", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "banks",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    name_ar = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    name_en = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true),
                    is_active = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_banks", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "cash_boxes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    balance_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cash_boxes", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pos_drafts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    owner_user_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_id = table.Column<long>(type: "bigint", nullable: true),
                    discount_type = table.Column<int>(type: "int", nullable: false),
                    discount_value = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    confirmed_invoice_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pos_drafts", x => x.id);
                    table.ForeignKey(
                        name: "fk_pos_drafts_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pos_drafts_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "sales_invoices",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    invoice_no = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    draft_id = table.Column<long>(type: "bigint", nullable: false),
                    confirmed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    customer_id = table.Column<long>(type: "bigint", nullable: false),
                    cashier_user_id = table.Column<long>(type: "bigint", nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    subtotal_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    discount_type = table.Column<int>(type: "int", nullable: false),
                    discount_value = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    discount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    net_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    net_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    paid_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    paid_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    remaining_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    remaining_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    change_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_in_words = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    customer_balance_before_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    customer_balance_after_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    print_count = table.Column<int>(type: "int", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_invoices", x => x.id);
                    table.ForeignKey(
                        name: "fk_sales_invoices_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_invoices_users_cashier_user_id",
                        column: x => x.cashier_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "treasury_movements",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    account_kind = table.Column<int>(type: "int", nullable: false),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    type = table.Column<int>(type: "int", nullable: false),
                    source_id = table.Column<long>(type: "bigint", nullable: false),
                    document_number = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    balance_after = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    description = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    user_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_treasury_movements", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "incoming_cheques",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    bank_id = table.Column<long>(type: "bigint", nullable: false),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    transaction_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: false),
                    customer_id = table.Column<long>(type: "bigint", nullable: false),
                    sales_invoice_id = table.Column<long>(type: "bigint", nullable: true),
                    sales_invoice_payment_id = table.Column<long>(type: "bigint", nullable: true),
                    deposit_bank_account_id = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<int>(type: "int", nullable: false),
                    received_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_incoming_cheques", x => x.id);
                    table.ForeignKey(
                        name: "fk_incoming_cheques_bank_accounts_deposit_bank_account_id",
                        column: x => x.deposit_bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_incoming_cheques_banks_bank_id",
                        column: x => x.bank_id,
                        principalTable: "banks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_incoming_cheques_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pos_draft_lines",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    pos_draft_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    product_id = table.Column<long>(type: "bigint", nullable: false),
                    batch_id = table.Column<long>(type: "bigint", nullable: true),
                    quantity = table.Column<int>(type: "int", nullable: false),
                    bonus_quantity = table.Column<int>(type: "int", nullable: false),
                    unit_price_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    price_overridden = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pos_draft_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_pos_draft_lines_pos_drafts_pos_draft_id",
                        column: x => x.pos_draft_id,
                        principalTable: "pos_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pos_draft_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pos_draft_lines_stock_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "stock_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pos_draft_payments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    pos_draft_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    bank_account_id = table.Column<long>(type: "bigint", nullable: true),
                    bank_id = table.Column<long>(type: "bigint", nullable: true),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    transaction_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: true),
                    notes = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pos_draft_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_pos_draft_payments_pos_drafts_pos_draft_id",
                        column: x => x.pos_draft_id,
                        principalTable: "pos_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "sales_invoice_lines",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    sales_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    product_id = table.Column<long>(type: "bigint", nullable: false),
                    product_code = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    product_name_ar = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    product_name_en = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    batch_id = table.Column<long>(type: "bigint", nullable: false),
                    batch_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    expiry_date = table.Column<DateTime>(type: "date", nullable: true),
                    quantity = table.Column<int>(type: "int", nullable: false),
                    bonus_quantity = table.Column<int>(type: "int", nullable: false),
                    unit_price_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    list_price_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    line_total_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_cost_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_invoice_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_sales_invoice_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_invoice_lines_sales_invoices_sales_invoice_id",
                        column: x => x.sales_invoice_id,
                        principalTable: "sales_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_invoice_lines_stock_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "stock_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "sales_invoice_payments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    sales_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    bank_account_id = table.Column<long>(type: "bigint", nullable: true),
                    bank_id = table.Column<long>(type: "bigint", nullable: true),
                    incoming_cheque_id = table.Column<long>(type: "bigint", nullable: true),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    transaction_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: true),
                    notes = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_invoice_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_sales_invoice_payments_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_invoice_payments_banks_bank_id",
                        column: x => x.bank_id,
                        principalTable: "banks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_invoice_payments_sales_invoices_sales_invoice_id",
                        column: x => x.sales_invoice_id,
                        principalTable: "sales_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_bank_name_account_number",
                table: "bank_accounts",
                columns: new[] { "bank_name", "account_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_banks_name_ar",
                table: "banks",
                column: "name_ar",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_bank_id_cheque_no",
                table: "incoming_cheques",
                columns: new[] { "bank_id", "cheque_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_cheque_date",
                table: "incoming_cheques",
                column: "cheque_date");

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_customer_id",
                table: "incoming_cheques",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_deposit_bank_account_id",
                table: "incoming_cheques",
                column: "deposit_bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_status",
                table: "incoming_cheques",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_pos_draft_lines_batch_id",
                table: "pos_draft_lines",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_pos_draft_lines_pos_draft_id",
                table: "pos_draft_lines",
                column: "pos_draft_id");

            migrationBuilder.CreateIndex(
                name: "ix_pos_draft_lines_product_id",
                table: "pos_draft_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_pos_draft_payments_pos_draft_id",
                table: "pos_draft_payments",
                column: "pos_draft_id");

            migrationBuilder.CreateIndex(
                name: "ix_pos_drafts_confirmed_invoice_id",
                table: "pos_drafts",
                column: "confirmed_invoice_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pos_drafts_customer_id",
                table: "pos_drafts",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_pos_drafts_owner_user_id_confirmed_invoice_id",
                table: "pos_drafts",
                columns: new[] { "owner_user_id", "confirmed_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_lines_batch_id",
                table: "sales_invoice_lines",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_lines_product_id_sales_invoice_id",
                table: "sales_invoice_lines",
                columns: new[] { "product_id", "sales_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_lines_sales_invoice_id",
                table: "sales_invoice_lines",
                column: "sales_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_payments_bank_account_id",
                table: "sales_invoice_payments",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_payments_bank_id",
                table: "sales_invoice_payments",
                column: "bank_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_payments_sales_invoice_id",
                table: "sales_invoice_payments",
                column: "sales_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_cashier_user_id",
                table: "sales_invoices",
                column: "cashier_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_confirmed_at_utc",
                table: "sales_invoices",
                column: "confirmed_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_customer_id_confirmed_at_utc",
                table: "sales_invoices",
                columns: new[] { "customer_id", "confirmed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_draft_id",
                table: "sales_invoices",
                column: "draft_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_invoice_no",
                table: "sales_invoices",
                column: "invoice_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_treasury_movements_account_kind_account_id_occurred_at_utc",
                table: "treasury_movements",
                columns: new[] { "account_kind", "account_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_treasury_movements_type_source_id_account_kind_account_id",
                table: "treasury_movements",
                columns: new[] { "type", "source_id", "account_kind", "account_id" },
                unique: true);
        
            // Plan 10 §8: POS / treasury permissions and discount limits for the ready-made roles (only where the role still exists).
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'sales.pos' AS code UNION ALL SELECT 'sales.discount' UNION ALL SELECT 'sales.change-price' UNION ALL SELECT 'sales.bonus' UNION ALL SELECT 'sales.invoices.view-all' UNION ALL SELECT 'sales.reprint' UNION ALL SELECT 'treasury.view' UNION ALL SELECT 'treasury.manage' UNION ALL SELECT 'banks.manage' UNION ALL SELECT 'cheques.view') p " +
                "WHERE r.normalized_name = 'MANAGER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'sales.pos' AS code UNION ALL SELECT 'sales.bonus' UNION ALL SELECT 'sales.discount') p " +
                "WHERE r.normalized_name = 'CASHIER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'sales.invoices.view-all' AS code UNION ALL SELECT 'sales.reprint' UNION ALL SELECT 'treasury.view' UNION ALL SELECT 'cheques.view') p " +
                "WHERE r.normalized_name = 'ACCOUNTANT' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("UPDATE roles SET max_discount_percent = 100 WHERE normalized_name = 'MANAGER';");
            migrationBuilder.Sql("UPDATE roles SET max_discount_percent = 5 WHERE normalized_name = 'CASHIER';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cash_boxes");

            migrationBuilder.DropTable(
                name: "incoming_cheques");

            migrationBuilder.DropTable(
                name: "pos_draft_lines");

            migrationBuilder.DropTable(
                name: "pos_draft_payments");

            migrationBuilder.DropTable(
                name: "sales_invoice_lines");

            migrationBuilder.DropTable(
                name: "sales_invoice_payments");

            migrationBuilder.DropTable(
                name: "treasury_movements");

            migrationBuilder.DropTable(
                name: "pos_drafts");

            migrationBuilder.DropTable(
                name: "bank_accounts");

            migrationBuilder.DropTable(
                name: "banks");

            migrationBuilder.DropTable(
                name: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "max_discount_percent",
                table: "roles");

            migrationBuilder.DropColumn(
                name: "is_cash_customer",
                table: "customers");
        }
    }
}
