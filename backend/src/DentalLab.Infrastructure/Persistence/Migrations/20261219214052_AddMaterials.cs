using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMaterials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "inventory");

            migrationBuilder.CreateTable(
                name: "material_categories",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_material_categories", x => x.Id);
                    table.CheckConstraint("ck_material_categories_name_not_blank", "btrim(\"Name\") <> ''");
                });

            migrationBuilder.CreateTable(
                name: "suppliers",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Phone = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_suppliers", x => x.Id);
                    table.CheckConstraint("ck_suppliers_name_not_blank", "btrim(\"Name\") <> ''");
                });

            migrationBuilder.CreateTable(
                name: "materials",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    QuantityDecimals = table.Column<int>(type: "integer", nullable: false),
                    MinimumQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: true),
                    TracksBatches = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CostAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    CostCurrency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_materials", x => x.Id);
                    table.CheckConstraint("ck_materials_code_upper", "\"Code\" = upper(btrim(\"Code\")) AND \"Code\" <> ''");
                    table.CheckConstraint("ck_materials_cost_all_whole", "\"CostCurrency\" IS DISTINCT FROM 'ALL' OR \"CostAmount\" = trunc(\"CostAmount\")");
                    table.CheckConstraint("ck_materials_cost_complete", "(\"CostAmount\" IS NULL) = (\"CostCurrency\" IS NULL)");
                    table.CheckConstraint("ck_materials_cost_currency", "\"CostCurrency\" IS NULL OR \"CostCurrency\" IN ('ALL', 'EUR')");
                    table.CheckConstraint("ck_materials_cost_not_negative", "\"CostAmount\" IS NULL OR \"CostAmount\" >= 0");
                    table.CheckConstraint("ck_materials_minimum_quantity", "\"MinimumQuantity\" IS NULL OR (\"MinimumQuantity\" >= 0 AND \"MinimumQuantity\" = round(\"MinimumQuantity\", \"QuantityDecimals\"))");
                    table.CheckConstraint("ck_materials_name_not_blank", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("ck_materials_quantity_decimals", "\"QuantityDecimals\" BETWEEN 0 AND 3");
                    table.CheckConstraint("ck_materials_unit_not_blank", "btrim(\"Unit\") <> ''");
                    table.ForeignKey(
                        name: "FK_materials_material_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalSchema: "inventory",
                        principalTable: "material_categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_materials_suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalSchema: "inventory",
                        principalTable: "suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "material_batches",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MaterialId = table.Column<Guid>(type: "uuid", nullable: false),
                    LotNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    NormalizedLotNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ExpiryDate = table.Column<DateOnly>(type: "date", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_material_batches", x => x.Id);
                    table.CheckConstraint("ck_material_batches_lot_not_blank", "btrim(\"LotNumber\") <> ''");
                    table.ForeignKey(
                        name: "FK_material_batches_materials_MaterialId",
                        column: x => x.MaterialId,
                        principalSchema: "inventory",
                        principalTable: "materials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_material_batches_MaterialId_NormalizedLotNumber",
                schema: "inventory",
                table: "material_batches",
                columns: new[] { "MaterialId", "NormalizedLotNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_material_categories_NormalizedName",
                schema: "inventory",
                table: "material_categories",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_materials_CategoryId",
                schema: "inventory",
                table: "materials",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_materials_Code",
                schema: "inventory",
                table: "materials",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_materials_Name",
                schema: "inventory",
                table: "materials",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_materials_SupplierId",
                schema: "inventory",
                table: "materials",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_suppliers_NormalizedName",
                schema: "inventory",
                table: "suppliers",
                column: "NormalizedName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "material_batches",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "materials",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "material_categories",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "suppliers",
                schema: "inventory");
        }
    }
}
