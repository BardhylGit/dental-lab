using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentPdfs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_pdfs",
                schema: "documents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentType = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TemplateVersion = table.Column<int>(type: "integer", nullable: false),
                    Snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StoredName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    GeneratedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    ClaimedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RetryAfter = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastFailure = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_pdfs", x => x.Id);
                    table.CheckConstraint("ck_document_pdfs_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_document_pdfs_claim", "(\"ClaimToken\" IS NULL) = (\"ClaimedUntil\" IS NULL)");
                    table.CheckConstraint("ck_document_pdfs_file", "(\"StoredName\" IS NULL AND \"Sha256\" IS NULL AND \"SizeBytes\" IS NULL AND \"GeneratedAt\" IS NULL) OR (\"StoredName\" ~ '^[0-9a-f]{32}\\.pdf$' AND \"Sha256\" ~ '^[0-9a-f]{64}$' AND \"SizeBytes\" > 0 AND \"GeneratedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_document_pdfs_number", "\"DocumentNumber\" ~ ('^' || \"DocumentType\" || '-[0-9]{4}-[0-9]{5,}$')");
                    table.CheckConstraint("ck_document_pdfs_template_version", "\"TemplateVersion\" > 0");
                    table.CheckConstraint("ck_document_pdfs_type", "\"DocumentType\" IN ('QUO', 'INV')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_document_pdfs_CreatedAt",
                schema: "documents",
                table: "document_pdfs",
                column: "CreatedAt",
                filter: "\"StoredName\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_document_pdfs_DocumentNumber",
                schema: "documents",
                table: "document_pdfs",
                column: "DocumentNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_document_pdfs_DocumentType_DocumentId",
                schema: "documents",
                table: "document_pdfs",
                columns: new[] { "DocumentType", "DocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_document_pdfs_StoredName",
                schema: "documents",
                table: "document_pdfs",
                column: "StoredName",
                unique: true);

            // Issued-document PDFs are immutable (T19, ADR 0004): the rendering snapshot, the document
            // identity and a recorded file never change, and rows are never deleted. Only the
            // generation state (claim, attempts, retry time, failure code) and the one-time recording
            // of the published file may be updated. The database owner (D029) could still drop the
            // trigger; that is the same accepted limitation as for the audit trail.
            migrationBuilder.Sql("""
                CREATE FUNCTION documents.protect_document_pdf() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP <> 'UPDATE' THEN
                        RAISE EXCEPTION 'document PDFs are never deleted (% rejected)', TG_OP
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;

                    IF NEW."Id" IS DISTINCT FROM OLD."Id"
                        OR NEW."DocumentType" IS DISTINCT FROM OLD."DocumentType"
                        OR NEW."DocumentId" IS DISTINCT FROM OLD."DocumentId"
                        OR NEW."DocumentNumber" IS DISTINCT FROM OLD."DocumentNumber"
                        OR NEW."TemplateVersion" IS DISTINCT FROM OLD."TemplateVersion"
                        OR NEW."Snapshot" IS DISTINCT FROM OLD."Snapshot"
                        OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt" THEN
                        RAISE EXCEPTION 'the snapshot of a document PDF is immutable'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;

                    IF OLD."StoredName" IS NOT NULL AND (
                        NEW."StoredName" IS DISTINCT FROM OLD."StoredName"
                        OR NEW."Sha256" IS DISTINCT FROM OLD."Sha256"
                        OR NEW."SizeBytes" IS DISTINCT FROM OLD."SizeBytes"
                        OR NEW."GeneratedAt" IS DISTINCT FROM OLD."GeneratedAt") THEN
                        RAISE EXCEPTION 'a generated document PDF is never replaced'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;

                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER document_pdfs_protect
                    BEFORE UPDATE OR DELETE ON documents.document_pdfs
                    FOR EACH ROW EXECUTE FUNCTION documents.protect_document_pdf();

                CREATE TRIGGER document_pdfs_reject_truncate
                    BEFORE TRUNCATE ON documents.document_pdfs
                    FOR EACH STATEMENT EXECUTE FUNCTION documents.protect_document_pdf();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_pdfs",
                schema: "documents");

            migrationBuilder.Sql("DROP FUNCTION documents.protect_document_pdf();");
        }
    }
}
