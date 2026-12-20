namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// T32 regression guard: the database protections that live outside the EF model (raw SQL in migrations)
/// and the key uniqueness guarantees exist and are enabled after migrating an empty database. A migration
/// that drops or recreates one of these tables or columns without restoring them fails here.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class DatabaseGuardTests(PostgresServerFixture server)
{
    /// <summary>Append-only audit, immutable PDF rows, payments and the inventory ledger (T09, T19, T26, T29).</summary>
    private static readonly string[] Triggers =
    [
        "audit.entries.entries_reject_update_delete",
        "audit.entries.entries_reject_truncate",
        "documents.document_pdfs.document_pdfs_protect",
        "documents.document_pdfs.document_pdfs_reject_truncate",
        "billing.payments.payments_guard",
        "billing.payment_allocations.payment_allocations_guard",
        "billing.payment_allocations.payment_allocations_within_total",
        "inventory.inventory_movements.inventory_movements_guard",
        "inventory.inventory_movements.inventory_movements_reject_truncate",
        "inventory.inventory_movements.inventory_movements_check",
        "inventory.materials.materials_movement_guard",
    ];

    /// <summary>Status-following keys and foreign keys added as raw SQL (T23, T26).</summary>
    private static readonly string[] RawConstraints =
    [
        "billing.invoices.AK_invoices_Id_Status",
        "billing.invoice_orders.FK_invoice_orders_invoices_InvoiceId_InvoiceStatus",
        "billing.payments.AK_payments_Id_Status",
        "billing.payment_allocations.FK_payment_allocations_payments_PaymentId_PaymentStatus",
        "billing.payment_allocations.FK_payment_allocations_invoices_InvoiceId_InvoiceStatus",
    ];

    /// <summary>Numbering, idempotency and duplicate-invoicing guarantees (T15, T20, T21, T23, T26, T29).</summary>
    private static readonly string[] UniqueIndexes =
    [
        "orders.orders.IX_orders_Number",
        "orders.orders.IX_orders_IdempotencyKey",
        "orders.orders.IX_orders_SourceQuotationId",
        "quotations.quotations.IX_quotations_Number",
        "quotations.quotations.IX_quotations_IssueIdempotencyKey",
        "billing.invoices.IX_invoices_Number",
        "billing.invoices.IX_invoices_IssueIdempotencyKey",
        "billing.invoice_orders.IX_invoice_orders_OrderId_active",
        "documents.document_pdfs.IX_document_pdfs_DocumentNumber",
    ];

    [Fact]
    public async Task RawSqlTriggersAndConstraintsExistAndAreEnabled()
    {
        await using var database = await server.CreateDatabaseAsync();
        await database.MigrateAsync();

        var triggers = await database.ScalarAsync<string>(
            """
            SELECT string_agg(n.nspname || '.' || c.relname || '.' || t.tgname, '|' ORDER BY 1)
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE NOT t.tgisinternal AND t.tgenabled <> 'D'
            """);
        var present = (triggers ?? string.Empty).Split('|');
        foreach (var trigger in Triggers)
        {
            Assert.Contains(trigger, present);
        }

        var constraints = (await database.ScalarAsync<string>(
            """
            SELECT string_agg(n.nspname || '.' || c.relname || '.' || k.conname, '|')
            FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE k.convalidated
            """) ?? string.Empty).Split('|');
        foreach (var constraint in RawConstraints)
        {
            Assert.Contains(constraint, constraints);
        }
    }

    [Fact]
    public async Task UniquenessGuaranteesExist()
    {
        await using var database = await server.CreateDatabaseAsync();
        await database.MigrateAsync();

        var indexes = (await database.ScalarAsync<string>(
            """
            SELECT string_agg(n.nspname || '.' || t.relname || '.' || i.relname, '|')
            FROM pg_index x
            JOIN pg_class i ON i.oid = x.indexrelid JOIN pg_class t ON t.oid = x.indrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE x.indisunique AND x.indisvalid
            """) ?? string.Empty).Split('|');
        foreach (var index in UniqueIndexes)
        {
            Assert.Contains(index, indexes);
        }

        // Only issued invoices count. PostgreSQL stores the predicate with a cast on the varchar column.
        var predicate = await database.ScalarAsync<string>(
            """
            SELECT pg_get_expr(x.indpred, x.indrelid) FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
            WHERE i.relname = 'IX_invoice_orders_OrderId_active'
            """);
        Assert.Matches("^\\(+\"InvoiceStatus\"\\)?(::text)? = 'Issued'::text\\)$", predicate);
    }
}
