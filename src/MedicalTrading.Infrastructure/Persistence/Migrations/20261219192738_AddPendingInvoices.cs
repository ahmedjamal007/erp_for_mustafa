using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedicalTrading.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "pending_at_utc",
                table: "pos_drafts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "pending_by_user_id",
                table: "pos_drafts",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_pos_drafts_pending_at_utc",
                table: "pos_drafts",
                column: "pending_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_pos_drafts_pending_by_user_id",
                table: "pos_drafts",
                column: "pending_by_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pos_drafts_users_pending_by_user_id",
                table: "pos_drafts",
                column: "pending_by_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pos_drafts_users_pending_by_user_id",
                table: "pos_drafts");

            migrationBuilder.DropIndex(
                name: "ix_pos_drafts_pending_at_utc",
                table: "pos_drafts");

            migrationBuilder.DropIndex(
                name: "ix_pos_drafts_pending_by_user_id",
                table: "pos_drafts");

            migrationBuilder.DropColumn(
                name: "pending_at_utc",
                table: "pos_drafts");

            migrationBuilder.DropColumn(
                name: "pending_by_user_id",
                table: "pos_drafts");
        }
    }
}
