using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "quotations");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_document_pdfs_Id_DocumentId_DocumentNumber",
                schema: "documents",
                table: "document_pdfs",
                columns: new[] { "Id", "DocumentId", "DocumentNumber" });

            migrationBuilder.CreateTable(
                name: "quotations",
                schema: "quotations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DentistId = table.Column<Guid>(type: "uuid", nullable: true),
                    PatientReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SourceOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IssueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ValidUntil = table.Column<DateOnly>(type: "date", nullable: true),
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
                    table.PrimaryKey("PK_quotations", x => x.Id);
                    table.UniqueConstraint("AK_quotations_Id_Currency", x => new { x.Id, x.Currency });
                    table.CheckConstraint("ck_quotations_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_quotations_fingerprint", "\"IssueRequestFingerprint\" IS NULL OR \"IssueRequestFingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_quotations_issue_fields", "(\"Number\" IS NULL) = (\"IssueDate\" IS NULL) AND (\"Number\" IS NULL) = (\"IssuedAt\" IS NULL) AND (\"Number\" IS NULL) = (\"PdfId\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueIdempotencyKey\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueRequestFingerprint\" IS NULL)");
                    table.CheckConstraint("ck_quotations_number_format", "\"Number\" IS NULL OR \"Number\" ~ '^QUO-[0-9]{4}-[0-9]{5,}$'");
                    table.CheckConstraint("ck_quotations_number_status", "(\"Status\" <> 'Draft' OR \"Number\" IS NULL) AND (\"Status\" <> 'Issued' OR \"Number\" IS NOT NULL)");
                    table.CheckConstraint("ck_quotations_status", "\"Status\" IN ('Draft', 'Issued', 'Cancelled')");
                    table.CheckConstraint("ck_quotations_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");
                    table.CheckConstraint("ck_quotations_total_not_negative", "\"Total\" >= 0");
                    table.ForeignKey(
                        name: "FK_quotations_customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "customers",
                        principalTable: "customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotations_dentists_DentistId_CustomerId",
                        columns: x => new { x.DentistId, x.CustomerId },
                        principalSchema: "customers",
                        principalTable: "dentists",
                        principalColumns: new[] { "Id", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotations_document_pdfs_PdfId_Id_Number",
                        columns: x => new { x.PdfId, x.Id, x.Number },
                        principalSchema: "documents",
                        principalTable: "document_pdfs",
                        principalColumns: new[] { "Id", "DocumentId", "DocumentNumber" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotations_orders_SourceOrderId_Currency",
                        columns: x => new { x.SourceOrderId, x.Currency },
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumns: new[] { "Id", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotations_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotations_users_IssuedByUserId",
                        column: x => x.IssuedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "quotation_items",
                schema: "quotations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    QuotationId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_quotation_items", x => x.Id);
                    table.CheckConstraint("ck_quotation_items_all_whole", "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\") AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
                    table.CheckConstraint("ck_quotation_items_arch", "\"Arch\" IS NULL OR \"Arch\" IN ('Upper', 'Lower', 'Both')");
                    table.CheckConstraint("ck_quotation_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_quotation_items_line_number_positive", "\"LineNumber\" > 0");
                    table.CheckConstraint("ck_quotation_items_line_total", "\"LineTotal\" = round(\"Quantity\" * \"UnitPrice\", CASE WHEN \"Currency\" = 'ALL' THEN 0 ELSE 2 END)");
                    table.CheckConstraint("ck_quotation_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");
                    table.CheckConstraint("ck_quotation_items_prices_not_negative", "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
                    table.CheckConstraint("ck_quotation_items_quantity_positive", "\"Quantity\" > 0");
                    table.CheckConstraint("ck_quotation_items_teeth", "\"Teeth\" <@ ARRAY[11, 12, 13, 14, 15, 16, 17, 18, 21, 22, 23, 24, 25, 26, 27, 28, 31, 32, 33, 34, 35, 36, 37, 38, 41, 42, 43, 44, 45, 46, 47, 48]::integer[] AND cardinality(\"Teeth\") <= 32");
                    table.ForeignKey(
                        name: "FK_quotation_items_products_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "catalog",
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_quotation_items_quotations_QuotationId_Currency",
                        columns: x => new { x.QuotationId, x.Currency },
                        principalSchema: "quotations",
                        principalTable: "quotations",
                        principalColumns: new[] { "Id", "Currency" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_quotation_items_ProductId",
                schema: "quotations",
                table: "quotation_items",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_quotation_items_QuotationId_Currency",
                schema: "quotations",
                table: "quotation_items",
                columns: new[] { "QuotationId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_quotation_items_QuotationId_LineNumber",
                schema: "quotations",
                table: "quotation_items",
                columns: new[] { "QuotationId", "LineNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_CreatedAt",
                schema: "quotations",
                table: "quotations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_quotations_CreatedByUserId",
                schema: "quotations",
                table: "quotations",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_quotations_CustomerId_CreatedAt",
                schema: "quotations",
                table: "quotations",
                columns: new[] { "CustomerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_DentistId_CustomerId",
                schema: "quotations",
                table: "quotations",
                columns: new[] { "DentistId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_IssueDate",
                schema: "quotations",
                table: "quotations",
                column: "IssueDate");

            migrationBuilder.CreateIndex(
                name: "IX_quotations_IssuedByUserId",
                schema: "quotations",
                table: "quotations",
                column: "IssuedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_quotations_IssueIdempotencyKey",
                schema: "quotations",
                table: "quotations",
                column: "IssueIdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotations_Number",
                schema: "quotations",
                table: "quotations",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotations_PdfId",
                schema: "quotations",
                table: "quotations",
                column: "PdfId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotations_PdfId_Id_Number",
                schema: "quotations",
                table: "quotations",
                columns: new[] { "PdfId", "Id", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_SourceOrderId_Currency",
                schema: "quotations",
                table: "quotations",
                columns: new[] { "SourceOrderId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_Status",
                schema: "quotations",
                table: "quotations",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quotation_items",
                schema: "quotations");

            migrationBuilder.DropTable(
                name: "quotations",
                schema: "quotations");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_document_pdfs_Id_DocumentId_DocumentNumber",
                schema: "documents",
                table: "document_pdfs");
        }
    }
}
