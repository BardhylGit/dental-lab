using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotationConversion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceQuotationId",
                schema: "orders",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_SourceQuotationId",
                schema: "orders",
                table: "orders",
                column: "SourceQuotationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_SourceQuotationId_Currency",
                schema: "orders",
                table: "orders",
                columns: new[] { "SourceQuotationId", "Currency" });

            migrationBuilder.AddForeignKey(
                name: "FK_orders_quotations_SourceQuotationId_Currency",
                schema: "orders",
                table: "orders",
                columns: new[] { "SourceQuotationId", "Currency" },
                principalSchema: "quotations",
                principalTable: "quotations",
                principalColumns: new[] { "Id", "Currency" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_orders_quotations_SourceQuotationId_Currency",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_orders_SourceQuotationId",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_orders_SourceQuotationId_Currency",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "SourceQuotationId",
                schema: "orders",
                table: "orders");
        }
    }
}
