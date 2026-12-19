using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_material_batches_Id_MaterialId",
                schema: "inventory",
                table: "material_batches",
                columns: new[] { "Id", "MaterialId" });

            migrationBuilder.CreateTable(
                name: "inventory_movements",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MaterialId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    MovementDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_movements", x => x.Id);
                    table.CheckConstraint("ck_inventory_movements_adjustment_reason", "\"Type\" <> 'Adjustment' OR \"Reason\" IS NOT NULL");
                    table.CheckConstraint("ck_inventory_movements_order_only_stock_out", "\"OrderId\" IS NULL OR \"Type\" = 'StockOut'");
                    table.CheckConstraint("ck_inventory_movements_quantity_sign", "(\"Type\" = 'StockIn' AND \"Quantity\" > 0) OR (\"Type\" = 'StockOut' AND \"Quantity\" < 0) OR (\"Type\" = 'Adjustment' AND \"Quantity\" <> 0)");
                    table.CheckConstraint("ck_inventory_movements_reason_not_blank", "\"Reason\" IS NULL OR btrim(\"Reason\") <> ''");
                    table.CheckConstraint("ck_inventory_movements_type", "\"Type\" IN ('StockIn', 'StockOut', 'Adjustment')");
                    table.ForeignKey(
                        name: "FK_inventory_movements_material_batches_BatchId_MaterialId",
                        columns: x => new { x.BatchId, x.MaterialId },
                        principalSchema: "inventory",
                        principalTable: "material_batches",
                        principalColumns: new[] { "Id", "MaterialId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_movements_materials_MaterialId",
                        column: x => x.MaterialId,
                        principalSchema: "inventory",
                        principalTable: "materials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_movements_orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "orders",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_inventory_movements_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_BatchId_MaterialId",
                schema: "inventory",
                table: "inventory_movements",
                columns: new[] { "BatchId", "MaterialId" });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_CreatedByUserId",
                schema: "inventory",
                table: "inventory_movements",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_IdempotencyKey",
                schema: "inventory",
                table: "inventory_movements",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_MaterialId_BatchId",
                schema: "inventory",
                table: "inventory_movements",
                columns: new[] { "MaterialId", "BatchId" });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_MaterialId_CreatedAt",
                schema: "inventory",
                table: "inventory_movements",
                columns: new[] { "MaterialId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_MovementDate",
                schema: "inventory",
                table: "inventory_movements",
                column: "MovementDate");

            migrationBuilder.CreateIndex(
                name: "IX_inventory_movements_OrderId",
                schema: "inventory",
                table: "inventory_movements",
                column: "OrderId");

            // The ledger is append-only: movements are never updated, deleted or truncated. Every inserted
            // movement locks its material row (as InventoryMovementService already does) and then re-checks,
            // against everything committed so far, that the batch matches the material's tracking, the
            // quantity fits the material's precision and neither the material nor the batch balance becomes
            // negative, so even a writer that skipped the service can't break stock integrity. A material's
            // tracking and unit can't change once it has movements, and its precision can't drop below
            // what any recorded movement needs; both sides lock the material row, so they serialize.
            migrationBuilder.Sql("""
                CREATE FUNCTION inventory.inventory_movements_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Inventory movements are never changed or deleted.' USING ERRCODE = 'restrict_violation';
                END $$;
                CREATE TRIGGER inventory_movements_guard BEFORE UPDATE OR DELETE ON inventory.inventory_movements
                    FOR EACH ROW EXECUTE FUNCTION inventory.inventory_movements_guard();
                CREATE TRIGGER inventory_movements_reject_truncate BEFORE TRUNCATE ON inventory.inventory_movements
                    FOR EACH STATEMENT EXECUTE FUNCTION inventory.inventory_movements_guard();

                CREATE FUNCTION inventory.inventory_movements_check() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    tracks_batches boolean;
                    quantity_decimals integer;
                    balance numeric;
                BEGIN
                    SELECT "TracksBatches", "QuantityDecimals" INTO tracks_batches, quantity_decimals
                        FROM inventory.materials WHERE "Id" = NEW."MaterialId" FOR UPDATE;
                    IF (NEW."BatchId" IS NULL) = tracks_batches THEN
                        RAISE EXCEPTION 'The movement batch does not match the material batch tracking.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_inventory_movements_batch_tracking';
                    END IF;
                    IF NEW."Quantity" <> round(NEW."Quantity", quantity_decimals) THEN
                        RAISE EXCEPTION 'The movement quantity exceeds the material precision.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_inventory_movements_quantity_scale';
                    END IF;
                    SELECT coalesce(sum("Quantity"), 0) INTO balance FROM inventory.inventory_movements
                        WHERE "MaterialId" = NEW."MaterialId";
                    IF balance < 0 THEN
                        RAISE EXCEPTION 'The material stock would become negative.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_inventory_movements_material_stock_not_negative';
                    END IF;
                    IF NEW."BatchId" IS NOT NULL THEN
                        SELECT coalesce(sum("Quantity"), 0) INTO balance FROM inventory.inventory_movements
                            WHERE "MaterialId" = NEW."MaterialId" AND "BatchId" = NEW."BatchId";
                        IF balance < 0 THEN
                            RAISE EXCEPTION 'The batch stock would become negative.'
                                USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_inventory_movements_batch_stock_not_negative';
                        END IF;
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER inventory_movements_check AFTER INSERT ON inventory.inventory_movements
                    FOR EACH ROW EXECUTE FUNCTION inventory.inventory_movements_check();

                CREATE FUNCTION inventory.materials_movement_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF (NEW."TracksBatches" IS DISTINCT FROM OLD."TracksBatches" OR NEW."Unit" IS DISTINCT FROM OLD."Unit")
                        AND EXISTS (SELECT 1 FROM inventory.inventory_movements WHERE "MaterialId" = OLD."Id") THEN
                        RAISE EXCEPTION 'Batch tracking and unit can''t change once the material has movements.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_materials_movement_history';
                    END IF;
                    IF NEW."QuantityDecimals" < OLD."QuantityDecimals"
                        AND EXISTS (SELECT 1 FROM inventory.inventory_movements WHERE "MaterialId" = OLD."Id"
                            AND "Quantity" <> round("Quantity", NEW."QuantityDecimals")) THEN
                        RAISE EXCEPTION 'The quantity precision is below what recorded movements need.'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_materials_movement_decimals';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER materials_movement_guard BEFORE UPDATE ON inventory.materials
                    FOR EACH ROW EXECUTE FUNCTION inventory.materials_movement_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER materials_movement_guard ON inventory.materials;
                DROP TRIGGER inventory_movements_check ON inventory.inventory_movements;
                DROP TRIGGER inventory_movements_reject_truncate ON inventory.inventory_movements;
                DROP TRIGGER inventory_movements_guard ON inventory.inventory_movements;
                DROP FUNCTION inventory.materials_movement_guard();
                DROP FUNCTION inventory.inventory_movements_check();
                DROP FUNCTION inventory.inventory_movements_guard();
                """);

            migrationBuilder.DropTable(
                name: "inventory_movements",
                schema: "inventory");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_material_batches_Id_MaterialId",
                schema: "inventory",
                table: "material_batches");
        }
    }
}
