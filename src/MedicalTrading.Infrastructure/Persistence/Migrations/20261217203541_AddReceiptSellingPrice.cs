using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReceiptSellingPrice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "retail_price_sdg",
                table: "stock_receipt_lines",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "retail_price_sdg",
                table: "stock_receipt_lines");
        }
    }
}
