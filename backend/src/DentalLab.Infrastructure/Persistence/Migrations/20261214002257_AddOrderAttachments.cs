using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "order_attachments",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    StoredName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Format = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UploadedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_attachments", x => x.Id);
                    table.CheckConstraint("ck_order_attachments_deletion", "(\"DeletedAt\" IS NULL) = (\"DeletedByUserId\" IS NULL)");
                    table.CheckConstraint("ck_order_attachments_format", "\"Format\" IN ('Jpeg', 'Png', 'Pdf', 'Stl', 'Ply', 'Obj')");
                    table.CheckConstraint("ck_order_attachments_sha256", "\"Sha256\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_order_attachments_size_positive", "\"SizeBytes\" > 0");
                    table.CheckConstraint("ck_order_attachments_stored_name", "\"StoredName\" ~ '^[0-9a-f]{32}\\.(jpg|png|pdf|stl|ply|obj)$'");
                    table.ForeignKey(
                        name: "FK_order_attachments_orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_order_attachments_users_DeletedByUserId",
                        column: x => x.DeletedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_order_attachments_users_UploadedByUserId",
                        column: x => x.UploadedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_order_attachments_DeletedByUserId",
                schema: "orders",
                table: "order_attachments",
                column: "DeletedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_order_attachments_OrderId_UploadedAt",
                schema: "orders",
                table: "order_attachments",
                columns: new[] { "OrderId", "UploadedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_order_attachments_StoredName",
                schema: "orders",
                table: "order_attachments",
                column: "StoredName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_order_attachments_UploadedByUserId",
                schema: "orders",
                table: "order_attachments",
                column: "UploadedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "order_attachments",
                schema: "orders");
        }
    }
}
