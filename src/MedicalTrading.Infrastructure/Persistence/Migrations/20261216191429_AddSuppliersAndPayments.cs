using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSuppliersAndPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "customer_payment_id",
                table: "incoming_cheques",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "decided_at_utc",
                table: "incoming_cheques",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "decided_by_user_id",
                table: "incoming_cheques",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "customer_payments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    payment_no = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    customer_id = table.Column<long>(type: "bigint", nullable: false),
                    paid_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    credited_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    balance_before_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    balance_after_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_in_words = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    request_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    print_count = table.Column<int>(type: "int", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_customer_payments_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "supplier_settings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false),
                    due_reminder_days = table.Column<int>(type: "int", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_settings", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "suppliers",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    code = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    phone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    phone_key = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true),
                    contact_person = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true),
                    address = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    default_currency = table.Column<int>(type: "int", nullable: false),
                    payment_terms_days = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("pk_suppliers", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "customer_payment_parts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    customer_payment_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_usd = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    bank_account_id = table.Column<long>(type: "bigint", nullable: true),
                    bank_id = table.Column<long>(type: "bigint", nullable: true),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    transaction_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: true),
                    notes = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    incoming_cheque_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_payment_parts", x => x.id);
                    table.ForeignKey(
                        name: "fk_customer_payment_parts_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_payment_parts_banks_bank_id",
                        column: x => x.bank_id,
                        principalTable: "banks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_payment_parts_customer_payments_customer_payment_id",
                        column: x => x.customer_payment_id,
                        principalTable: "customer_payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_payment_parts_incoming_cheques_incoming_cheque_id",
                        column: x => x.incoming_cheque_id,
                        principalTable: "incoming_cheques",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "purchase_invoices",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    invoice_no = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    supplier_id = table.Column<long>(type: "bigint", nullable: false),
                    supplier_invoice_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    invoice_date = table.Column<DateTime>(type: "date", nullable: false),
                    due_date = table.Column<DateTime>(type: "date", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    subtotal = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    discount_type = table.Column<int>(type: "int", nullable: false),
                    discount_value = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    discount_amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    total = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    total_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    paid = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    request_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_invoices", x => x.id);
                    table.ForeignKey(
                        name: "fk_purchase_invoices_suppliers_supplier_id",
                        column: x => x.supplier_id,
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "supplier_ledger_entries",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    supplier_id = table.Column<long>(type: "bigint", nullable: false),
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
                    table.PrimaryKey("pk_supplier_ledger_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_ledger_entries_suppliers_supplier_id",
                        column: x => x.supplier_id,
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "purchase_attachments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    purchase_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    file_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    content_type = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    size_bytes = table.Column<int>(type: "int", nullable: false),
                    content = table.Column<byte[]>(type: "mediumblob", nullable: false),
                    uploaded_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    uploaded_by_user_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_attachments", x => x.id);
                    table.ForeignKey(
                        name: "fk_purchase_attachments_purchase_invoices_purchase_invoice_id",
                        column: x => x.purchase_invoice_id,
                        principalTable: "purchase_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_attachments_users_uploaded_by_user_id",
                        column: x => x.uploaded_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "purchase_invoice_lines",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    purchase_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    product_id = table.Column<long>(type: "bigint", nullable: false),
                    batch_id = table.Column<long>(type: "bigint", nullable: false),
                    batch_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    expiry_date = table.Column<DateTime>(type: "date", nullable: false),
                    quantity = table.Column<int>(type: "int", nullable: false),
                    bonus_quantity = table.Column<int>(type: "int", nullable: false),
                    unit_price = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    line_total = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_cost_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    new_retail_price_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_invoice_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_purchase_invoice_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_invoice_lines_purchase_invoices_purchase_invoice_id",
                        column: x => x.purchase_invoice_id,
                        principalTable: "purchase_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_invoice_lines_stock_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "stock_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "supplier_payments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    payment_no = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    supplier_id = table.Column<long>(type: "bigint", nullable: false),
                    payment_date = table.Column<DateTime>(type: "date", nullable: false),
                    exchange_rate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    value_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    ledger_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    unallocated_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    purchase_invoice_id = table.Column<long>(type: "bigint", nullable: true),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    request_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    print_count = table.Column<int>(type: "int", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_payments_purchase_invoices_purchase_invoice_id",
                        column: x => x.purchase_invoice_id,
                        principalTable: "purchase_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_payments_suppliers_supplier_id",
                        column: x => x.supplier_id,
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "outgoing_cheques",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    bank_account_id = table.Column<long>(type: "bigint", nullable: false),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: false),
                    supplier_id = table.Column<long>(type: "bigint", nullable: false),
                    supplier_payment_id = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    issued_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    decided_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    decided_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    notes = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    updated_by_user_id = table.Column<long>(type: "bigint", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outgoing_cheques", x => x.id);
                    table.ForeignKey(
                        name: "fk_outgoing_cheques_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_outgoing_cheques_supplier_payments_supplier_payment_id",
                        column: x => x.supplier_payment_id,
                        principalTable: "supplier_payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_outgoing_cheques_suppliers_supplier_id",
                        column: x => x.supplier_id,
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "supplier_payment_allocations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    supplier_payment_id = table.Column<long>(type: "bigint", nullable: false),
                    purchase_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    ledger_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_payment_allocations", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_payment_allocations_purchase_invoices_purchase_invo~",
                        column: x => x.purchase_invoice_id,
                        principalTable: "purchase_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_payment_allocations_supplier_payments_supplier_paym~",
                        column: x => x.supplier_payment_id,
                        principalTable: "supplier_payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "supplier_payment_parts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    supplier_payment_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "int", nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    currency = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_sdg = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    bank_account_id = table.Column<long>(type: "bigint", nullable: true),
                    cheque_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    cheque_date = table.Column<DateTime>(type: "date", nullable: true),
                    transaction_no = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true),
                    notes = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    outgoing_cheque_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_payment_parts", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_payment_parts_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_payment_parts_outgoing_cheques_outgoing_cheque_id",
                        column: x => x.outgoing_cheque_id,
                        principalTable: "outgoing_cheques",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_payment_parts_supplier_payments_supplier_payment_id",
                        column: x => x.supplier_payment_id,
                        principalTable: "supplier_payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_incoming_cheques_customer_payment_id",
                table: "incoming_cheques",
                column: "customer_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_payment_parts_bank_account_id",
                table: "customer_payment_parts",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_payment_parts_bank_id",
                table: "customer_payment_parts",
                column: "bank_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_payment_parts_customer_payment_id",
                table: "customer_payment_parts",
                column: "customer_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_payment_parts_incoming_cheque_id",
                table: "customer_payment_parts",
                column: "incoming_cheque_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_payments_customer_id_paid_at_utc",
                table: "customer_payments",
                columns: new[] { "customer_id", "paid_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_payments_payment_no",
                table: "customer_payments",
                column: "payment_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_payments_request_id",
                table: "customer_payments",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_cheques_bank_account_id_cheque_no",
                table: "outgoing_cheques",
                columns: new[] { "bank_account_id", "cheque_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_cheques_status_cheque_date",
                table: "outgoing_cheques",
                columns: new[] { "status", "cheque_date" });

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_cheques_supplier_id",
                table: "outgoing_cheques",
                column: "supplier_id");

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_cheques_supplier_payment_id",
                table: "outgoing_cheques",
                column: "supplier_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_attachments_purchase_invoice_id",
                table: "purchase_attachments",
                column: "purchase_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_attachments_uploaded_by_user_id",
                table: "purchase_attachments",
                column: "uploaded_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoice_lines_batch_id",
                table: "purchase_invoice_lines",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoice_lines_product_id_purchase_invoice_id",
                table: "purchase_invoice_lines",
                columns: new[] { "product_id", "purchase_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoice_lines_purchase_invoice_id",
                table: "purchase_invoice_lines",
                column: "purchase_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoices_invoice_date",
                table: "purchase_invoices",
                column: "invoice_date");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoices_invoice_no",
                table: "purchase_invoices",
                column: "invoice_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoices_request_id",
                table: "purchase_invoices",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoices_status_due_date",
                table: "purchase_invoices",
                columns: new[] { "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_invoices_supplier_id_supplier_invoice_no",
                table: "purchase_invoices",
                columns: new[] { "supplier_id", "supplier_invoice_no" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_ledger_entries_entry_type_source_id",
                table: "supplier_ledger_entries",
                columns: new[] { "entry_type", "source_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_ledger_entries_supplier_id_entry_date_utc",
                table: "supplier_ledger_entries",
                columns: new[] { "supplier_id", "entry_date_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_allocations_purchase_invoice_id_supplier_pa~",
                table: "supplier_payment_allocations",
                columns: new[] { "purchase_invoice_id", "supplier_payment_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_allocations_supplier_payment_id",
                table: "supplier_payment_allocations",
                column: "supplier_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_parts_bank_account_id",
                table: "supplier_payment_parts",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_parts_outgoing_cheque_id",
                table: "supplier_payment_parts",
                column: "outgoing_cheque_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_parts_supplier_payment_id",
                table: "supplier_payment_parts",
                column: "supplier_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_payment_no",
                table: "supplier_payments",
                column: "payment_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_purchase_invoice_id",
                table: "supplier_payments",
                column: "purchase_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_request_id",
                table: "supplier_payments",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_supplier_id_payment_date",
                table: "supplier_payments",
                columns: new[] { "supplier_id", "payment_date" });

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_code",
                table: "suppliers",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_name",
                table: "suppliers",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_phone_key",
                table: "suppliers",
                column: "phone_key",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_incoming_cheques_customer_payments_customer_payment_id",
                table: "incoming_cheques",
                column: "customer_payment_id",
                principalTable: "customer_payments",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Plan 11 §9: default roles get the new permissions (an administrator can change them later).
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'suppliers.view' AS code UNION ALL SELECT 'suppliers.manage' UNION ALL SELECT 'suppliers.pay' UNION ALL SELECT 'suppliers.statement' UNION ALL SELECT 'purchases.invoices.create' UNION ALL SELECT 'purchases.invoices.edit' UNION ALL SELECT 'customers.payments.receive' UNION ALL SELECT 'treasury.cheques.in.manage' UNION ALL SELECT 'treasury.cheques.out.manage') p " +
                "WHERE r.normalized_name = 'MANAGER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'suppliers.view' AS code UNION ALL SELECT 'suppliers.manage' UNION ALL SELECT 'purchases.invoices.create') p " +
                "WHERE r.normalized_name = 'STOREKEEPER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'suppliers.view' AS code UNION ALL SELECT 'suppliers.manage' UNION ALL SELECT 'suppliers.pay' UNION ALL SELECT 'suppliers.statement' UNION ALL SELECT 'treasury.cheques.out.manage' UNION ALL SELECT 'customers.payments.receive' UNION ALL SELECT 'treasury.cheques.in.manage') p " +
                "WHERE r.normalized_name = 'ACCOUNTANT' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO role_permissions (role_id, permission) SELECT r.id, p.code FROM roles r CROSS JOIN (SELECT 'customers.payments.receive' AS code) p " +
                "WHERE r.normalized_name = 'CASHIER' AND NOT EXISTS (SELECT 1 FROM role_permissions x WHERE x.role_id = r.id AND x.permission = p.code);");
            migrationBuilder.Sql("INSERT INTO supplier_settings (id, due_reminder_days, created_at_utc, version) SELECT 1, 3, UTC_TIMESTAMP(6), 1 FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM supplier_settings WHERE id = 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission IN ('suppliers.view', 'suppliers.manage', 'suppliers.pay', 'suppliers.statement', 'purchases.invoices.create', 'purchases.invoices.edit', 'customers.payments.receive', 'treasury.cheques.in.manage', 'treasury.cheques.out.manage');");

            migrationBuilder.DropForeignKey(
                name: "fk_incoming_cheques_customer_payments_customer_payment_id",
                table: "incoming_cheques");

            migrationBuilder.DropTable(
                name: "customer_payment_parts");

            migrationBuilder.DropTable(
                name: "purchase_attachments");

            migrationBuilder.DropTable(
                name: "purchase_invoice_lines");

            migrationBuilder.DropTable(
                name: "supplier_ledger_entries");

            migrationBuilder.DropTable(
                name: "supplier_payment_allocations");

            migrationBuilder.DropTable(
                name: "supplier_payment_parts");

            migrationBuilder.DropTable(
                name: "supplier_settings");

            migrationBuilder.DropTable(
                name: "customer_payments");

            migrationBuilder.DropTable(
                name: "outgoing_cheques");

            migrationBuilder.DropTable(
                name: "supplier_payments");

            migrationBuilder.DropTable(
                name: "purchase_invoices");

            migrationBuilder.DropTable(
                name: "suppliers");

            migrationBuilder.DropIndex(
                name: "ix_incoming_cheques_customer_payment_id",
                table: "incoming_cheques");

            migrationBuilder.DropColumn(
                name: "customer_payment_id",
                table: "incoming_cheques");

            migrationBuilder.DropColumn(
                name: "decided_at_utc",
                table: "incoming_cheques");

            migrationBuilder.DropColumn(
                name: "decided_by_user_id",
                table: "incoming_cheques");
        }
    }
}
