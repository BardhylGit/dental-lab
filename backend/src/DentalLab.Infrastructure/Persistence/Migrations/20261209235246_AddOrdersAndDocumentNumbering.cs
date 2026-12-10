using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrdersAndDocumentNumbering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "documents");

            migrationBuilder.EnsureSchema(
                name: "orders");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_dentists_Id_CustomerId",
                schema: "customers",
                table: "dentists",
                columns: new[] { "Id", "CustomerId" });

            migrationBuilder.CreateTable(
                name: "document_sequences",
                schema: "documents",
                columns: table => new
                {
                    DocumentType = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    LastNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_sequences", x => new { x.DocumentType, x.Year });
                    table.CheckConstraint("ck_document_sequences_last_number_positive", "\"LastNumber\" > 0");
                    table.CheckConstraint("ck_document_sequences_type", "\"DocumentType\" IN ('ORD', 'QUO', 'INV')");
                    table.CheckConstraint("ck_document_sequences_year", "\"Year\" BETWEEN 2000 AND 9999");
                });

            migrationBuilder.CreateTable(
                name: "orders",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DentistId = table.Column<Guid>(type: "uuid", nullable: true),
                    PatientReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReceivedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestFingerprint = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_orders", x => x.Id);
                    table.UniqueConstraint("AK_orders_Id_Currency", x => new { x.Id, x.Currency });
                    table.CheckConstraint("ck_orders_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_orders_due_after_received", "\"DueDate\" IS NULL OR \"DueDate\" >= \"ReceivedDate\"");
                    table.CheckConstraint("ck_orders_fingerprint", "\"RequestFingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_orders_number_format", "\"Number\" ~ '^ORD-[0-9]{4}-[0-9]{5,}$'");
                    table.CheckConstraint("ck_orders_status", "\"Status\" IN ('Pending', 'InProgress', 'Ready', 'Delivered', 'Cancelled')");
                    table.CheckConstraint("ck_orders_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");
                    table.CheckConstraint("ck_orders_total_not_negative", "\"Total\" >= 0");
                    table.ForeignKey(
                        name: "FK_orders_customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "customers",
                        principalTable: "customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_orders_dentists_DentistId_CustomerId",
                        columns: x => new { x.DentistId, x.CustomerId },
                        principalSchema: "customers",
                        principalTable: "dentists",
                        principalColumns: new[] { "Id", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_orders_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "order_assignments",
                schema: "orders",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_assignments", x => new { x.OrderId, x.UserId });
                    table.ForeignKey(
                        name: "FK_order_assignments_orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_order_assignments_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "order_items",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProductUnit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    Teeth = table.Column<int[]>(type: "integer[]", nullable: false),
                    Arch = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Shade = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    StandardPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    SuggestedPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PriceSource = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LineTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_items", x => x.Id);
                    table.CheckConstraint("ck_order_items_all_whole", "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\") AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
                    table.CheckConstraint("ck_order_items_arch", "\"Arch\" IS NULL OR \"Arch\" IN ('Upper', 'Lower', 'Both')");
                    table.CheckConstraint("ck_order_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_order_items_line_number_positive", "\"LineNumber\" > 0");
                    table.CheckConstraint("ck_order_items_line_total", "\"LineTotal\" = round(\"Quantity\" * \"UnitPrice\", CASE WHEN \"Currency\" = 'ALL' THEN 0 ELSE 2 END)");
                    table.CheckConstraint("ck_order_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");
                    table.CheckConstraint("ck_order_items_prices_not_negative", "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
                    table.CheckConstraint("ck_order_items_quantity_positive", "\"Quantity\" > 0");
                    table.CheckConstraint("ck_order_items_teeth", "\"Teeth\" <@ ARRAY[11, 12, 13, 14, 15, 16, 17, 18, 21, 22, 23, 24, 25, 26, 27, 28, 31, 32, 33, 34, 35, 36, 37, 38, 41, 42, 43, 44, 45, 46, 47, 48]::integer[] AND cardinality(\"Teeth\") <= 32");
                    table.ForeignKey(
                        name: "FK_order_items_orders_OrderId_Currency",
                        columns: x => new { x.OrderId, x.Currency },
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumns: new[] { "Id", "Currency" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_order_items_products_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "catalog",
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_order_assignments_UserId",
                schema: "orders",
                table: "order_assignments",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_order_items_OrderId_Currency",
                schema: "orders",
                table: "order_items",
                columns: new[] { "OrderId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_order_items_OrderId_LineNumber",
                schema: "orders",
                table: "order_items",
                columns: new[] { "OrderId", "LineNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_order_items_ProductId",
                schema: "orders",
                table: "order_items",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_orders_CreatedAt",
                schema: "orders",
                table: "orders",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_orders_CreatedByUserId",
                schema: "orders",
                table: "orders",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_orders_CustomerId_CreatedAt",
                schema: "orders",
                table: "orders",
                columns: new[] { "CustomerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_DentistId_CustomerId",
                schema: "orders",
                table: "orders",
                columns: new[] { "DentistId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_IdempotencyKey",
                schema: "orders",
                table: "orders",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_Number",
                schema: "orders",
                table: "orders",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_Status",
                schema: "orders",
                table: "orders",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_sequences",
                schema: "documents");

            migrationBuilder.DropTable(
                name: "order_assignments",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "order_items",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "orders",
                schema: "orders");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_dentists_Id_CustomerId",
                schema: "customers",
                table: "dentists");
        }
    }
}
