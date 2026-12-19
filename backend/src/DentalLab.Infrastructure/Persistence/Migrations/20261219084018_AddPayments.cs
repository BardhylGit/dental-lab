using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_invoices_Id_CustomerId_Currency",
                schema: "billing",
                table: "invoices",
                columns: new[] { "Id", "CustomerId", "Currency" });

            migrationBuilder.CreateTable(
                name: "payments",
                schema: "billing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PaymentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestFingerprint = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ReversedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReversedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payments", x => x.Id);
                    table.UniqueConstraint("AK_payments_Id_CustomerId_Currency", x => new { x.Id, x.CustomerId, x.Currency });
                    table.CheckConstraint("ck_payments_amount_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
                    table.CheckConstraint("ck_payments_amount_positive", "\"Amount\" > 0");
                    table.CheckConstraint("ck_payments_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_payments_fingerprint", "\"RequestFingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_payments_method", "\"Method\" IN ('Cash', 'BankTransfer', 'Other')");
                    table.CheckConstraint("ck_payments_reversal_fields", "(\"Status\" = 'Reversed') = (\"ReversedAt\" IS NOT NULL) AND (\"Status\" = 'Reversed') = (\"ReversedByUserId\" IS NOT NULL) AND (\"Status\" = 'Reversed') = (\"ReversalReason\" IS NOT NULL)");
                    table.CheckConstraint("ck_payments_status", "\"Status\" IN ('Active', 'Reversed')");
                    table.ForeignKey(
                        name: "FK_payments_customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "customers",
                        principalTable: "customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_payments_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_payments_users_ReversedByUserId",
                        column: x => x.ReversedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_allocations",
                schema: "billing",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PaymentStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    InvoiceStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_allocations", x => new { x.PaymentId, x.InvoiceId });
                    table.CheckConstraint("ck_payment_allocations_active_invoice_issued", "\"PaymentStatus\" <> 'Active' OR \"InvoiceStatus\" = 'Issued'");
                    table.CheckConstraint("ck_payment_allocations_amount_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
                    table.CheckConstraint("ck_payment_allocations_amount_positive", "\"Amount\" > 0");
                    table.CheckConstraint("ck_payment_allocations_currency", "\"Currency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_payment_allocations_invoice_status", "\"InvoiceStatus\" IN ('Draft', 'Issued', 'Cancelled')");
                    table.CheckConstraint("ck_payment_allocations_payment_status", "\"PaymentStatus\" IN ('Active', 'Reversed')");
                    table.ForeignKey(
                        name: "FK_payment_allocations_invoices_InvoiceId_CustomerId_Currency",
                        columns: x => new { x.InvoiceId, x.CustomerId, x.Currency },
                        principalSchema: "billing",
                        principalTable: "invoices",
                        principalColumns: new[] { "Id", "CustomerId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_payment_allocations_payments_PaymentId_CustomerId_Currency",
                        columns: x => new { x.PaymentId, x.CustomerId, x.Currency },
                        principalSchema: "billing",
                        principalTable: "payments",
                        principalColumns: new[] { "Id", "CustomerId", "Currency" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_payment_allocations_InvoiceId_CustomerId_Currency",
                schema: "billing",
                table: "payment_allocations",
                columns: new[] { "InvoiceId", "CustomerId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_payment_allocations_InvoiceId_PaymentStatus",
                schema: "billing",
                table: "payment_allocations",
                columns: new[] { "InvoiceId", "PaymentStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_payment_allocations_PaymentId_CustomerId_Currency",
                schema: "billing",
                table: "payment_allocations",
                columns: new[] { "PaymentId", "CustomerId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_CreatedByUserId",
                schema: "billing",
                table: "payments",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_payments_CustomerId_PaymentDate",
                schema: "billing",
                table: "payments",
                columns: new[] { "CustomerId", "PaymentDate" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_IdempotencyKey",
                schema: "billing",
                table: "payments",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payments_PaymentDate",
                schema: "billing",
                table: "payments",
                column: "PaymentDate");

            migrationBuilder.CreateIndex(
                name: "IX_payments_ReversedByUserId",
                schema: "billing",
                table: "payments",
                column: "ReversedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_payments_Status",
                schema: "billing",
                table: "payments",
                column: "Status");

            // T26 (not expressible in the EF model, which can't change key values): allocations keep copies of
            // their payment's and invoice's status, maintained by cascading foreign keys. With the check
            // ck_payment_allocations_active_invoice_issued this means: an active allocation exists only on an
            // issued invoice, so cancelling an invoice with active allocations fails in the database, and
            // reversing a payment releases its allocations in the same statement. The invoice side reuses
            // AK_invoices_Id_Status from 20261218062709_AddInvoices (unchanged here).
            migrationBuilder.Sql("""
                ALTER TABLE billing.payments ADD CONSTRAINT "AK_payments_Id_Status" UNIQUE ("Id", "Status");
                ALTER TABLE billing.payment_allocations ADD CONSTRAINT "FK_payment_allocations_payments_PaymentId_PaymentStatus"
                    FOREIGN KEY ("PaymentId", "PaymentStatus") REFERENCES billing.payments ("Id", "Status")
                    ON UPDATE CASCADE ON DELETE RESTRICT;
                ALTER TABLE billing.payment_allocations ADD CONSTRAINT "FK_payment_allocations_invoices_InvoiceId_InvoiceStatus"
                    FOREIGN KEY ("InvoiceId", "InvoiceStatus") REFERENCES billing.invoices ("Id", "Status")
                    ON UPDATE CASCADE ON DELETE RESTRICT;
                """);

            // Payments and allocations are never deleted; a payment changes only by its reversal, an allocation
            // only through the status copies. Active allocations never exceed the invoice total: the insert
            // trigger locks the invoice row (as the service already does) and sums the active allocations
            // committed so far, so even a writer that skipped the service couldn't overpay an invoice.
            migrationBuilder.Sql("""
                CREATE FUNCTION billing.payments_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Payments are never deleted.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    IF OLD."Status" <> 'Active' OR NEW."Status" <> 'Reversed'
                        OR NEW."Id" IS DISTINCT FROM OLD."Id"
                        OR NEW."CustomerId" IS DISTINCT FROM OLD."CustomerId"
                        OR NEW."Currency" IS DISTINCT FROM OLD."Currency"
                        OR NEW."Amount" IS DISTINCT FROM OLD."Amount"
                        OR NEW."Method" IS DISTINCT FROM OLD."Method"
                        OR NEW."PaymentDate" IS DISTINCT FROM OLD."PaymentDate"
                        OR NEW."Reference" IS DISTINCT FROM OLD."Reference"
                        OR NEW."Notes" IS DISTINCT FROM OLD."Notes"
                        OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt"
                        OR NEW."CreatedByUserId" IS DISTINCT FROM OLD."CreatedByUserId"
                        OR NEW."IdempotencyKey" IS DISTINCT FROM OLD."IdempotencyKey"
                        OR NEW."RequestFingerprint" IS DISTINCT FROM OLD."RequestFingerprint" THEN
                        RAISE EXCEPTION 'A payment changes only by its reversal.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER payments_guard BEFORE UPDATE OR DELETE ON billing.payments
                    FOR EACH ROW EXECUTE FUNCTION billing.payments_guard();

                CREATE FUNCTION billing.payment_allocations_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Payment allocations are never deleted.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    IF NEW."PaymentId" IS DISTINCT FROM OLD."PaymentId"
                        OR NEW."InvoiceId" IS DISTINCT FROM OLD."InvoiceId"
                        OR NEW."CustomerId" IS DISTINCT FROM OLD."CustomerId"
                        OR NEW."Currency" IS DISTINCT FROM OLD."Currency"
                        OR NEW."Amount" IS DISTINCT FROM OLD."Amount"
                        OR (OLD."PaymentStatus" = 'Reversed' AND NEW."PaymentStatus" <> 'Reversed') THEN
                        RAISE EXCEPTION 'A payment allocation never changes.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER payment_allocations_guard BEFORE UPDATE OR DELETE ON billing.payment_allocations
                    FOR EACH ROW EXECUTE FUNCTION billing.payment_allocations_guard();

                CREATE FUNCTION billing.payment_allocations_within_total() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    invoice_total numeric(18,2);
                    allocated numeric(18,2);
                BEGIN
                    SELECT "Total" INTO invoice_total FROM billing.invoices WHERE "Id" = NEW."InvoiceId" FOR UPDATE;
                    SELECT coalesce(sum("Amount"), 0) INTO allocated FROM billing.payment_allocations
                        WHERE "InvoiceId" = NEW."InvoiceId" AND "PaymentStatus" = 'Active';
                    IF allocated > invoice_total THEN
                        RAISE EXCEPTION 'The active payment allocations exceed the invoice total.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_allocations_within_invoice_total';
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER payment_allocations_within_total AFTER INSERT ON billing.payment_allocations
                    FOR EACH ROW WHEN (NEW."PaymentStatus" = 'Active') EXECUTE FUNCTION billing.payment_allocations_within_total();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER payment_allocations_within_total ON billing.payment_allocations;
                DROP TRIGGER payment_allocations_guard ON billing.payment_allocations;
                DROP TRIGGER payments_guard ON billing.payments;
                DROP FUNCTION billing.payment_allocations_within_total();
                DROP FUNCTION billing.payment_allocations_guard();
                DROP FUNCTION billing.payments_guard();
                ALTER TABLE billing.payment_allocations DROP CONSTRAINT "FK_payment_allocations_invoices_InvoiceId_InvoiceStatus";
                ALTER TABLE billing.payment_allocations DROP CONSTRAINT "FK_payment_allocations_payments_PaymentId_PaymentStatus";
                ALTER TABLE billing.payments DROP CONSTRAINT "AK_payments_Id_Status";
                """);

            migrationBuilder.DropTable(
                name: "payment_allocations",
                schema: "billing");

            migrationBuilder.DropTable(
                name: "payments",
                schema: "billing");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_invoices_Id_CustomerId_Currency",
                schema: "billing",
                table: "invoices");
        }
    }
}
