using DentalLab.Application.Inventory;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Inventory;

/// <summary>A category of materials (T28), only for grouping. Names are unique ignoring case.</summary>
public sealed class MaterialCategory
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-case name for case-insensitive uniqueness.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>A supplier of materials (T28). Names are unique ignoring case; suppliers with history are deactivated, never deleted.</summary>
public sealed class Supplier
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-case name for case-insensitive uniqueness.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Address { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>
/// A material the laboratory keeps in stock (T28, D017). The code is unique (upper case). Quantities of
/// the material are <c>numeric(18,3)</c> with at most <see cref="QuantityDecimals"/> decimals. The cost is
/// optional and informational (no valuation): both cost columns are null or both are set. There is no stock
/// column: stock is derived from the inventory ledger (T29), which references materials and batches with
/// restricting foreign keys, so a material with history is deactivated rather than deleted.
/// </summary>
public sealed class Material
{
    public Guid Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Unit of measure as shown to users (for example "g", "ml", "copë").</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>Decimals the unit allows (0–3).</summary>
    public int QuantityDecimals { get; set; }

    /// <summary>Minimum stock level for later stock checks (T29); null means no minimum.</summary>
    public decimal? MinimumQuantity { get; set; }

    public Guid? CategoryId { get; set; }

    public MaterialCategory? Category { get; set; }

    public Guid? SupplierId { get; set; }

    public Supplier? Supplier { get; set; }

    /// <summary>When set, batches (lot, optional expiry) are recorded for the material and later movements need one.</summary>
    public bool TracksBatches { get; set; }

    public bool IsActive { get; set; } = true;

    public decimal? CostAmount { get; set; }

    public string? CostCurrency { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>) of the material and its cost.</summary>
    public uint Version { get; set; }
}

/// <summary>
/// A batch (lot) of a batch-tracked material (T28, D017) with an optional expiry date (a business date).
/// Lot numbers are unique per material ignoring case. Later inventory movements reference batches with a
/// restricting foreign key; a batch with history is deactivated rather than deleted.
/// </summary>
public sealed class MaterialBatch
{
    public Guid Id { get; set; }

    public Guid MaterialId { get; set; }

    public string LotNumber { get; set; } = string.Empty;

    /// <summary>Upper-case lot number for case-insensitive uniqueness per material.</summary>
    public string NormalizedLotNumber { get; set; } = string.Empty;

    public DateOnly? ExpiryDate { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>
/// An immutable inventory ledger entry (T29, D017). <see cref="Quantity"/> is signed (<c>StockOut</c>
/// negative) and stored as <c>numeric(18,3)</c> exactly as entered. Stock is the sum of the quantities per
/// material (and per batch); it is never stored. Rows are never updated or deleted (database triggers):
/// corrections are new movements. The batch reference is composite (<c>BatchId</c>, <c>MaterialId</c>), so a
/// batch always belongs to the movement's material.
/// </summary>
public sealed class InventoryMovement
{
    public Guid Id { get; set; }

    public string Type { get; set; } = string.Empty;

    public Guid MaterialId { get; set; }

    public Material? Material { get; set; }

    public Guid? BatchId { get; set; }

    public MaterialBatch? Batch { get; set; }

    public decimal Quantity { get; set; }

    /// <summary>Business date of the movement (Europe/Tirane), never in the future when recorded.</summary>
    public DateOnly MovementDate { get; set; }

    /// <summary>Only for a <c>StockOut</c>: the order the material was used for.</summary>
    public Guid? OrderId { get; set; }

    public string? Reason { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid CreatedByUserId { get; set; }

    /// <summary>The client's <c>Idempotency-Key</c> of the recording request (unique).</summary>
    public Guid IdempotencyKey { get; set; }

    /// <summary>SHA-256 of the normalized request, to tell a retry from a different request with the same key.</summary>
    public string RequestFingerprint { get; set; } = string.Empty;
}

internal sealed class InventoryMovementConfiguration : IEntityTypeConfiguration<InventoryMovement>
{
    public const string IdempotencyIndexName = "IX_inventory_movements_IdempotencyKey";

    /// <summary>Raised by the insert trigger when a material's stock would become negative.</summary>
    public const string MaterialStockConstraintName = "ck_inventory_movements_material_stock_not_negative";

    /// <summary>Raised by the insert trigger when a batch's stock would become negative.</summary>
    public const string BatchStockConstraintName = "ck_inventory_movements_batch_stock_not_negative";

    /// <summary>Raised by the insert trigger when the batch reference doesn't match the material's batch tracking.</summary>
    public const string BatchTrackingConstraintName = "ck_inventory_movements_batch_tracking";

    /// <summary>Raised by the insert trigger when the quantity has more decimals than the material's unit allows.</summary>
    public const string QuantityScaleConstraintName = "ck_inventory_movements_quantity_scale";

    /// <summary>Raised by the materials trigger when a change contradicts the recorded movements.</summary>
    public const string MaterialHistoryConstraintName = "ck_materials_movement_history";

    /// <summary>Raised by the materials trigger when the decimals would drop below a recorded quantity's precision.</summary>
    public const string MaterialDecimalsConstraintName = "ck_materials_movement_decimals";

    public void Configure(EntityTypeBuilder<InventoryMovement> builder)
    {
        builder.ToTable("inventory_movements", DbSchemas.Inventory, table =>
        {
            table.HasCheckConstraint("ck_inventory_movements_type", "\"Type\" IN ('StockIn', 'StockOut', 'Adjustment')");
            table.HasCheckConstraint(
                "ck_inventory_movements_quantity_sign",
                "(\"Type\" = 'StockIn' AND \"Quantity\" > 0) OR (\"Type\" = 'StockOut' AND \"Quantity\" < 0) OR (\"Type\" = 'Adjustment' AND \"Quantity\" <> 0)");
            table.HasCheckConstraint("ck_inventory_movements_order_only_stock_out", "\"OrderId\" IS NULL OR \"Type\" = 'StockOut'");
            table.HasCheckConstraint("ck_inventory_movements_adjustment_reason", "\"Type\" <> 'Adjustment' OR \"Reason\" IS NOT NULL");
            table.HasCheckConstraint("ck_inventory_movements_reason_not_blank", "\"Reason\" IS NULL OR btrim(\"Reason\") <> ''");
        });
        builder.HasKey(movement => movement.Id);
        builder.Property(movement => movement.Id).ValueGeneratedNever();
        builder.Property(movement => movement.Type).HasMaxLength(20).IsRequired();
        builder.Property(movement => movement.Quantity).HasPrecision(18, 3);
        builder.Property(movement => movement.Reason).HasMaxLength(InventoryMovementLimits.MaxReasonLength);
        builder.Property(movement => movement.RequestFingerprint).HasMaxLength(64).IsRequired();

        builder.HasIndex(movement => movement.IdempotencyKey, IdempotencyIndexName).IsUnique();
        builder.HasIndex(movement => new { movement.MaterialId, movement.BatchId });
        builder.HasIndex(movement => new { movement.MaterialId, movement.CreatedAt });
        builder.HasIndex(movement => movement.OrderId);
        builder.HasIndex(movement => movement.MovementDate);

        builder.HasOne(movement => movement.Material).WithMany().HasForeignKey(movement => movement.MaterialId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(movement => movement.Batch).WithMany()
            .HasForeignKey(movement => new { movement.BatchId, movement.MaterialId })
            .HasPrincipalKey(batch => new { batch.Id, batch.MaterialId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Orders.Order>().WithMany().HasForeignKey(movement => movement.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Identity.ApplicationUser>().WithMany().HasForeignKey(movement => movement.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MaterialCategoryConfiguration : IEntityTypeConfiguration<MaterialCategory>
{
    public void Configure(EntityTypeBuilder<MaterialCategory> builder)
    {
        builder.ToTable("material_categories", DbSchemas.Inventory, table =>
            table.HasCheckConstraint("ck_material_categories_name_not_blank", "btrim(\"Name\") <> ''"));
        builder.HasKey(category => category.Id);
        builder.Property(category => category.Id).ValueGeneratedNever();
        builder.Property(category => category.Name).HasMaxLength(InventoryLimits.MaxCategoryNameLength).IsRequired();
        builder.Property(category => category.NormalizedName).HasMaxLength(InventoryLimits.MaxCategoryNameLength).IsRequired();
        builder.Property(category => category.Version).IsRowVersion();
        builder.HasIndex(category => category.NormalizedName).IsUnique();
    }
}

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> builder)
    {
        builder.ToTable("suppliers", DbSchemas.Inventory, table =>
            table.HasCheckConstraint("ck_suppliers_name_not_blank", "btrim(\"Name\") <> ''"));
        builder.HasKey(supplier => supplier.Id);
        builder.Property(supplier => supplier.Id).ValueGeneratedNever();
        builder.Property(supplier => supplier.Name).HasMaxLength(InventoryLimits.MaxSupplierNameLength).IsRequired();
        builder.Property(supplier => supplier.NormalizedName).HasMaxLength(InventoryLimits.MaxSupplierNameLength).IsRequired();
        builder.Property(supplier => supplier.Phone).HasMaxLength(InventoryLimits.MaxPhoneLength);
        builder.Property(supplier => supplier.Email).HasMaxLength(InventoryLimits.MaxEmailLength);
        builder.Property(supplier => supplier.Address).HasMaxLength(InventoryLimits.MaxAddressLength);
        builder.Property(supplier => supplier.Version).IsRowVersion();
        builder.HasIndex(supplier => supplier.NormalizedName).IsUnique();
    }
}

internal sealed class MaterialConfiguration : IEntityTypeConfiguration<Material>
{
    public void Configure(EntityTypeBuilder<Material> builder)
    {
        builder.ToTable("materials", DbSchemas.Inventory, table =>
        {
            table.HasCheckConstraint("ck_materials_code_upper", "\"Code\" = upper(btrim(\"Code\")) AND \"Code\" <> ''");
            table.HasCheckConstraint("ck_materials_name_not_blank", "btrim(\"Name\") <> ''");
            table.HasCheckConstraint("ck_materials_unit_not_blank", "btrim(\"Unit\") <> ''");
            table.HasCheckConstraint("ck_materials_quantity_decimals", "\"QuantityDecimals\" BETWEEN 0 AND 3");
            table.HasCheckConstraint(
                "ck_materials_minimum_quantity",
                "\"MinimumQuantity\" IS NULL OR (\"MinimumQuantity\" >= 0 AND \"MinimumQuantity\" = round(\"MinimumQuantity\", \"QuantityDecimals\"))");
            table.HasCheckConstraint("ck_materials_cost_complete", "(\"CostAmount\" IS NULL) = (\"CostCurrency\" IS NULL)");
            table.HasCheckConstraint("ck_materials_cost_currency", "\"CostCurrency\" IS NULL OR \"CostCurrency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_materials_cost_not_negative", "\"CostAmount\" IS NULL OR \"CostAmount\" >= 0");
            table.HasCheckConstraint("ck_materials_cost_all_whole", "\"CostCurrency\" IS DISTINCT FROM 'ALL' OR \"CostAmount\" = trunc(\"CostAmount\")");
        });
        builder.HasKey(material => material.Id);
        builder.Property(material => material.Id).ValueGeneratedNever();
        builder.Property(material => material.Code).HasMaxLength(InventoryLimits.MaxCodeLength).IsRequired();
        builder.Property(material => material.Name).HasMaxLength(InventoryLimits.MaxNameLength).IsRequired();
        builder.Property(material => material.Unit).HasMaxLength(InventoryLimits.MaxUnitLength).IsRequired();
        builder.Property(material => material.MinimumQuantity).HasPrecision(18, 3);
        builder.Property(material => material.CostAmount).HasPrecision(18, 2);
        builder.Property(material => material.CostCurrency).HasMaxLength(3).IsFixedLength();
        builder.Property(material => material.Version).IsRowVersion();

        builder.HasIndex(material => material.Code).IsUnique();
        builder.HasIndex(material => material.Name);
        builder.HasOne(material => material.Category).WithMany().HasForeignKey(material => material.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(material => material.Supplier).WithMany().HasForeignKey(material => material.SupplierId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MaterialBatchConfiguration : IEntityTypeConfiguration<MaterialBatch>
{
    public void Configure(EntityTypeBuilder<MaterialBatch> builder)
    {
        builder.ToTable("material_batches", DbSchemas.Inventory, table =>
            table.HasCheckConstraint("ck_material_batches_lot_not_blank", "btrim(\"LotNumber\") <> ''"));
        builder.HasKey(batch => batch.Id);
        builder.Property(batch => batch.Id).ValueGeneratedNever();
        builder.Property(batch => batch.LotNumber).HasMaxLength(InventoryLimits.MaxLotNumberLength).IsRequired();
        builder.Property(batch => batch.NormalizedLotNumber).HasMaxLength(InventoryLimits.MaxLotNumberLength).IsRequired();
        builder.Property(batch => batch.Version).IsRowVersion();

        builder.HasIndex(batch => new { batch.MaterialId, batch.NormalizedLotNumber }).IsUnique();
        builder.HasOne<Material>().WithMany().HasForeignKey(batch => batch.MaterialId).OnDelete(DeleteBehavior.Restrict);
    }
}
