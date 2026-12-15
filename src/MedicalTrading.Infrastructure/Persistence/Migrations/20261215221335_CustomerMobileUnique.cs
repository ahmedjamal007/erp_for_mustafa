using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerMobileUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_customers_mobile",
                table: "customers");

            migrationBuilder.AddColumn<string>(
                name: "mobile_key",
                table: "customers",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true);

            // Fill the key for existing customers the same way as Customer.MobileKeyOf: digits only, +249 / 00249 -> 0.
            migrationBuilder.Sql("UPDATE customers SET mobile_key = NULLIF(REGEXP_REPLACE(mobile, '[^0-9]', ''), '') WHERE mobile IS NOT NULL;");
            migrationBuilder.Sql("UPDATE customers SET mobile_key = SUBSTRING(mobile_key, 3) WHERE mobile_key LIKE '00%';");
            migrationBuilder.Sql("UPDATE customers SET mobile_key = CONCAT('0', SUBSTRING(mobile_key, 4)) WHERE mobile_key LIKE '249%' AND CHAR_LENGTH(mobile_key) = 12;");
            // Numbers entered twice before the rule existed: the oldest customer keeps the number; the others keep showing it
            // but must get a different number the next time they are saved.
            migrationBuilder.Sql("UPDATE customers c JOIN (SELECT mobile_key, MIN(id) AS keep_id FROM customers WHERE mobile_key IS NOT NULL " +
                "GROUP BY mobile_key HAVING COUNT(*) > 1) d ON c.mobile_key = d.mobile_key AND c.id <> d.keep_id SET c.mobile_key = NULL;");

            migrationBuilder.CreateIndex(
                name: "ix_customers_mobile_key",
                table: "customers",
                column: "mobile_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_customers_mobile_key",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "mobile_key",
                table: "customers");

            migrationBuilder.CreateIndex(
                name: "ix_customers_mobile",
                table: "customers",
                column: "mobile");
        }
    }
}
