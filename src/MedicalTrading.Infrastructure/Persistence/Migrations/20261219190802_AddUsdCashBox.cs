using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUsdCashBox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "balance_sdg",
                table: "cash_boxes",
                newName: "balance");

            migrationBuilder.AddColumn<int>(
                name: "currency",
                table: "cash_boxes",
                type: "int",
                nullable: false,
                defaultValue: 1); // the existing box is the SDG box (Currency.Sdg = 1); the USD box is added at start-up
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "currency",
                table: "cash_boxes");

            migrationBuilder.RenameColumn(
                name: "balance",
                table: "cash_boxes",
                newName: "balance_sdg");
        }
    }
}
