using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// T09: the laboratory settings singleton (seeded with an empty name, patient-reference printing
    /// off) and the append-only audit table with its UPDATE/DELETE/TRUNCATE-rejecting triggers.
    /// Additive only; earlier migrations are unchanged.
    /// </summary>
    public partial class AddSettingsAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.EnsureSchema(
                name: "settings");

            migrationBuilder.CreateTable(
                name: "entries",
                schema: "audit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorUserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Changes = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_entries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "laboratory_settings",
                schema: "settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Phone = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Website = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BusinessIdentifier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AllBankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AllIban = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: true),
                    AllSwift = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    EurBankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    EurIban = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: true),
                    EurSwift = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    PrintPatientReferenceOnQuotations = table.Column<bool>(type: "boolean", nullable: false),
                    PrintPatientReferenceOnInvoices = table.Column<bool>(type: "boolean", nullable: false),
                    LogoFileName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LogoContentType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    LogoSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    LogoSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LogoUploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_laboratory_settings", x => x.Id);
                    table.CheckConstraint("ck_laboratory_settings_singleton", "\"Id\" = 1");
                });

            migrationBuilder.InsertData(
                schema: "settings",
                table: "laboratory_settings",
                columns: new[] { "Id", "Address", "AllBankName", "AllIban", "AllSwift", "BusinessIdentifier", "Email", "EurBankName", "EurIban", "EurSwift", "LogoContentType", "LogoFileName", "LogoSha256", "LogoSizeBytes", "LogoUploadedAt", "Name", "Phone", "PrintPatientReferenceOnInvoices", "PrintPatientReferenceOnQuotations", "Website" },
                values: new object[] { 1, null, null, null, null, null, null, null, null, null, null, null, null, null, null, "", null, false, false, null });

            migrationBuilder.CreateIndex(
                name: "IX_entries_Action",
                schema: "audit",
                table: "entries",
                column: "Action");

            migrationBuilder.CreateIndex(
                name: "IX_entries_ActorUserId",
                schema: "audit",
                table: "entries",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_entries_EntityType_EntityId",
                schema: "audit",
                table: "entries",
                columns: new[] { "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_entries_OccurredAt",
                schema: "audit",
                table: "entries",
                column: "OccurredAt");

            // Audit rows are insert-only (T09, ADR 0003): a trigger rejects every UPDATE, DELETE and
            // TRUNCATE, so neither the application nor an accidental statement can change the trail.
            // The database owner (D029) could still drop the trigger; that is an accepted limitation.
            migrationBuilder.Sql("""
                CREATE FUNCTION audit.reject_entry_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'audit entries are append-only (% rejected)', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;

                CREATE TRIGGER entries_reject_update_delete
                    BEFORE UPDATE OR DELETE ON audit.entries
                    FOR EACH ROW EXECUTE FUNCTION audit.reject_entry_change();

                CREATE TRIGGER entries_reject_truncate
                    BEFORE TRUNCATE ON audit.entries
                    FOR EACH STATEMENT EXECUTE FUNCTION audit.reject_entry_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping the table removes its triggers; the function goes with it.
            migrationBuilder.DropTable(
                name: "entries",
                schema: "audit");

            migrationBuilder.DropTable(
                name: "laboratory_settings",
                schema: "settings");

            migrationBuilder.Sql("DROP FUNCTION audit.reject_entry_change();");
        }
    }
}
