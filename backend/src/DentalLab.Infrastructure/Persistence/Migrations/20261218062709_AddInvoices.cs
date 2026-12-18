using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "billing");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_orders_Id_CustomerId_Currency",
                schema: "orders",
                table: "orders",
                columns: new[] { "Id", "CustomerId", "Currency" });

            migrationBuilder.CreateTable(
                name: "invoices",
                schema: "billing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DentistId = table.Column<Guid>(type: "uuid", nullable: true),
                    PatientReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IssueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IssuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IssuedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IssueIdempotencyKey = table.Column<Guid>(type: "uuid", nullable: true),
                    IssueRequestFingerprint = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    PdfId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invoices", x => x.Id);
                    table.UniqueConstraint("AK_invoices_Id_Currency_Kind", x => new { x.Id, x.Currency, x.Kind });
                    table.UniqueConstraint("AK_invoices_Id_CustomerId_Currency_Kind", x => new { x.Id, x.CustomerId, x.Currency, x.Kind });
                    table.CheckConstraint("ck_invoices_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_invoices_fingerprint", "\"IssueRequestFingerprint\" IS NULL OR \"IssueRequestFingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_invoices_issue_fields", "(\"Number\" IS NULL) = (\"IssueDate\" IS NULL) AND (\"Number\" IS NULL) = (\"IssuedAt\" IS NULL) AND (\"Number\" IS NULL) = (\"PdfId\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueIdempotencyKey\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueRequestFingerprint\" IS NULL)");
                    table.CheckConstraint("ck_invoices_kind", "\"Kind\" IN ('Direct', 'Orders')");
                    table.CheckConstraint("ck_invoices_number_format", "\"Number\" IS NULL OR \"Number\" ~ '^INV-[0-9]{4}-[0-9]{5,}$'");
                    table.CheckConstraint("ck_invoices_number_status", "(\"Status\" <> 'Draft' OR \"Number\" IS NULL) AND (\"Status\" <> 'Issued' OR \"Number\" IS NOT NULL)");
                    table.CheckConstraint("ck_invoices_order_parties", "\"Kind\" = 'Direct' OR (\"DentistId\" IS NULL AND \"PatientReference\" IS NULL)");
                    table.CheckConstraint("ck_invoices_status", "\"Status\" IN ('Draft', 'Issued', 'Cancelled')");
                    table.CheckConstraint("ck_invoices_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");
                    table.CheckConstraint("ck_invoices_total_not_negative", "\"Total\" >= 0");
                    table.ForeignKey(
                        name: "FK_invoices_customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "customers",
                        principalTable: "customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoices_dentists_DentistId_CustomerId",
                        columns: x => new { x.DentistId, x.CustomerId },
                        principalSchema: "customers",
                        principalTable: "dentists",
                        principalColumns: new[] { "Id", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoices_document_pdfs_PdfId_Id_Number",
                        columns: x => new { x.PdfId, x.Id, x.Number },
                        principalSchema: "documents",
                        principalTable: "document_pdfs",
                        principalColumns: new[] { "Id", "DocumentId", "DocumentNumber" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoices_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoices_users_IssuedByUserId",
                        column: x => x.IssuedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoice_orders",
                schema: "billing",
                columns: table => new
                {
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    InvoiceKind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    InvoiceStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invoice_orders", x => new { x.InvoiceId, x.OrderId });
                    table.CheckConstraint("ck_invoice_orders_invoice_status", "\"InvoiceStatus\" IN ('Draft', 'Issued', 'Cancelled')");
                    table.CheckConstraint("ck_invoice_orders_kind", "\"InvoiceKind\" = 'Orders'");
                    table.ForeignKey(
                        name: "FK_invoice_orders_invoices_InvoiceId_CustomerId_Currency_Invoi~",
                        columns: x => new { x.InvoiceId, x.CustomerId, x.Currency, x.InvoiceKind },
                        principalSchema: "billing",
                        principalTable: "invoices",
                        principalColumns: new[] { "Id", "CustomerId", "Currency", "Kind" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoice_orders_orders_OrderId_CustomerId_Currency",
                        columns: x => new { x.OrderId, x.CustomerId, x.Currency },
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumns: new[] { "Id", "CustomerId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoice_items",
                schema: "billing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    InvoiceKind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    SourceOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceOrderItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProductUnit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    StandardPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    SuggestedPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PriceSource = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LineTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invoice_items", x => x.Id);
                    table.CheckConstraint("ck_invoice_items_all_whole", "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\") AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
                    table.CheckConstraint("ck_invoice_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_invoice_items_line_number_positive", "\"LineNumber\" > 0");
                    table.CheckConstraint("ck_invoice_items_line_total", "\"LineTotal\" = round(\"Quantity\" * \"UnitPrice\", CASE WHEN \"Currency\" = 'ALL' THEN 0 ELSE 2 END)");
                    table.CheckConstraint("ck_invoice_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");
                    table.CheckConstraint("ck_invoice_items_prices_not_negative", "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
                    table.CheckConstraint("ck_invoice_items_quantity_positive", "\"Quantity\" > 0");
                    table.CheckConstraint("ck_invoice_items_source", "(\"InvoiceKind\" = 'Direct' AND \"SourceOrderId\" IS NULL AND \"SourceOrderItemId\" IS NULL) OR (\"InvoiceKind\" = 'Orders' AND \"SourceOrderId\" IS NOT NULL AND \"SourceOrderItemId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_invoice_items_invoice_orders_InvoiceId_SourceOrderId",
                        columns: x => new { x.InvoiceId, x.SourceOrderId },
                        principalSchema: "billing",
                        principalTable: "invoice_orders",
                        principalColumns: new[] { "InvoiceId", "OrderId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_invoice_items_invoices_InvoiceId_Currency_InvoiceKind",
                        columns: x => new { x.InvoiceId, x.Currency, x.InvoiceKind },
                        principalSchema: "billing",
                        principalTable: "invoices",
                        principalColumns: new[] { "Id", "Currency", "Kind" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_invoice_items_products_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "catalog",
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_invoice_items_InvoiceId_Currency_InvoiceKind",
                schema: "billing",
                table: "invoice_items",
                columns: new[] { "InvoiceId", "Currency", "InvoiceKind" });

            migrationBuilder.CreateIndex(
                name: "IX_invoice_items_InvoiceId_LineNumber",
                schema: "billing",
                table: "invoice_items",
                columns: new[] { "InvoiceId", "LineNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_invoice_items_InvoiceId_SourceOrderId",
                schema: "billing",
                table: "invoice_items",
                columns: new[] { "InvoiceId", "SourceOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_invoice_items_ProductId",
                schema: "billing",
                table: "invoice_items",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_invoice_orders_InvoiceId_CustomerId_Currency_InvoiceKind",
                schema: "billing",
                table: "invoice_orders",
                columns: new[] { "InvoiceId", "CustomerId", "Currency", "InvoiceKind" });

            migrationBuilder.CreateIndex(
                name: "IX_invoice_orders_OrderId",
                schema: "billing",
                table: "invoice_orders",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_invoice_orders_OrderId_active",
                schema: "billing",
                table: "invoice_orders",
                column: "OrderId",
                unique: true,
                filter: "\"InvoiceStatus\" = 'Issued'");

            migrationBuilder.CreateIndex(
                name: "IX_invoice_orders_OrderId_CustomerId_Currency",
                schema: "billing",
                table: "invoice_orders",
                columns: new[] { "OrderId", "CustomerId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_invoices_CreatedAt",
                schema: "billing",
                table: "invoices",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_CreatedByUserId",
                schema: "billing",
                table: "invoices",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_CustomerId_CreatedAt",
                schema: "billing",
                table: "invoices",
                columns: new[] { "CustomerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_invoices_DentistId_CustomerId",
                schema: "billing",
                table: "invoices",
                columns: new[] { "DentistId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_invoices_IssueDate",
                schema: "billing",
                table: "invoices",
                column: "IssueDate");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_IssuedByUserId",
                schema: "billing",
                table: "invoices",
                column: "IssuedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_IssueIdempotencyKey",
                schema: "billing",
                table: "invoices",
                column: "IssueIdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_Number",
                schema: "billing",
                table: "invoices",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_PdfId",
                schema: "billing",
                table: "invoices",
                column: "PdfId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_PdfId_Id_Number",
                schema: "billing",
                table: "invoices",
                columns: new[] { "PdfId", "Id", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_invoices_Status",
                schema: "billing",
                table: "invoices",
                column: "Status");

            // Order links follow their invoice's status (T23, not expressible in the EF model, which can't
            // change key values): issuing the invoice activates its links (the partial unique index
            // IX_invoice_orders_OrderId_active then allows each order on one issued invoice only), and
            // cancelling it (T24) releases them, in the same statement as the status change.
            migrationBuilder.Sql("""
                ALTER TABLE billing.invoices ADD CONSTRAINT "AK_invoices_Id_Status" UNIQUE ("Id", "Status");
                ALTER TABLE billing.invoice_orders ADD CONSTRAINT "FK_invoice_orders_invoices_InvoiceId_InvoiceStatus"
                    FOREIGN KEY ("InvoiceId", "InvoiceStatus") REFERENCES billing.invoices ("Id", "Status")
                    ON UPDATE CASCADE ON DELETE RESTRICT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE billing.invoice_orders DROP CONSTRAINT "FK_invoice_orders_invoices_InvoiceId_InvoiceStatus";
                ALTER TABLE billing.invoices DROP CONSTRAINT "AK_invoices_Id_Status";
                """);

            migrationBuilder.DropTable(
                name: "invoice_items",
                schema: "billing");

            migrationBuilder.DropTable(
                name: "invoice_orders",
                schema: "billing");

            migrationBuilder.DropTable(
                name: "invoices",
                schema: "billing");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_orders_Id_CustomerId_Currency",
                schema: "orders",
                table: "orders");
        }
    }
}
