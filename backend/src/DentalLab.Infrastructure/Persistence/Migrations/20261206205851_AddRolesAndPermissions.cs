using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// T07: application roles, the seeded permission catalog and exactly one role per user (D026).
    /// </summary>
    /// <remarks>
    /// Hand-edited after scaffolding to preserve existing data:
    /// <list type="bullet">
    /// <item>Existing users get <c>FullName</c> = <c>UserName</c>.</item>
    /// <item><c>RoleId</c> is added as nullable, backfilled, then made <c>NOT NULL</c>. Before T07 the only
    /// way to create a user was the one-time <c>bootstrap-admin</c> command, so existing users are the
    /// bootstrap administrator: when any user exists, an "Administrator" role with every catalog
    /// permission is created and assigned to them (the decision log deferred this assignment to T07).
    /// An empty database gets no role; <c>bootstrap-admin</c> creates it.</item>
    /// </list>
    /// </remarks>
    public partial class AddRolesAndPermissions : Migration
    {
        /// <summary>Id of the role created for pre-T07 users (only when users exist).</summary>
        private const string ExistingUsersRoleId = "6f1d3c8e-2b57-4a0e-9d55-7c4b1e0a9f31";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FullName",
                schema: "identity",
                table: "users",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""UPDATE identity.users SET "FullName" = COALESCE("UserName", '') WHERE "FullName" = '';""");

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                schema: "identity",
                table: "users",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "permissions",
                schema: "identity",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_permissions", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "roles",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "role_permissions",
                schema: "identity",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_role_permissions", x => new { x.RoleId, x.Permission });
                    table.ForeignKey(
                        name: "FK_role_permissions_permissions_Permission",
                        column: x => x.Permission,
                        principalSchema: "identity",
                        principalTable: "permissions",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_role_permissions_roles_RoleId",
                        column: x => x.RoleId,
                        principalSchema: "identity",
                        principalTable: "roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                schema: "identity",
                table: "permissions",
                column: "Code",
                values: new object[]
                {
                    "Attachments.Manage",
                    "Attachments.View",
                    "Audit.View",
                    "Customers.Manage",
                    "Customers.View",
                    "Dashboard.View",
                    "Inventory.Manage",
                    "Inventory.View",
                    "Invoices.Cancel",
                    "Invoices.Create",
                    "Invoices.View",
                    "Materials.Manage",
                    "Materials.View",
                    "Materials.ViewCost",
                    "Orders.Assign",
                    "Orders.Cancel",
                    "Orders.Create",
                    "Orders.Edit",
                    "Orders.Reopen",
                    "Orders.UpdateStatus",
                    "Orders.View",
                    "Payments.Manage",
                    "Payments.Reverse",
                    "Payments.View",
                    "Prices.Manage",
                    "Prices.ManageCustomerPrices",
                    "Prices.Override",
                    "Prices.View",
                    "Products.Manage",
                    "Products.View",
                    "Quotations.Cancel",
                    "Quotations.Issue",
                    "Quotations.Manage",
                    "Quotations.View",
                    "Reports.View",
                    "Roles.Manage",
                    "Settings.Manage",
                    "Users.Manage"
                });

            migrationBuilder.AddColumn<Guid>(
                name: "RoleId",
                schema: "identity",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql($"""
                INSERT INTO identity.roles ("Id", "Name", "NormalizedName", "Description")
                SELECT '{ExistingUsersRoleId}', 'Administrator', 'ADMINISTRATOR', 'Roli fillestar i administratorit, me të gjitha të drejtat.'
                WHERE EXISTS (SELECT 1 FROM identity.users);

                INSERT INTO identity.role_permissions ("RoleId", "Permission")
                SELECT '{ExistingUsersRoleId}', p."Code" FROM identity.permissions p
                WHERE EXISTS (SELECT 1 FROM identity.roles WHERE "Id" = '{ExistingUsersRoleId}');

                UPDATE identity.users SET "RoleId" = '{ExistingUsersRoleId}' WHERE "RoleId" IS NULL;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "RoleId",
                schema: "identity",
                table: "users",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_users_RoleId",
                schema: "identity",
                table: "users",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_role_permissions_Permission",
                schema: "identity",
                table: "role_permissions",
                column: "Permission");

            migrationBuilder.CreateIndex(
                name: "IX_roles_NormalizedName",
                schema: "identity",
                table: "roles",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_users_roles_RoleId",
                schema: "identity",
                table: "users",
                column: "RoleId",
                principalSchema: "identity",
                principalTable: "roles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_users_roles_RoleId",
                schema: "identity",
                table: "users");

            migrationBuilder.DropTable(
                name: "role_permissions",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "permissions",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "roles",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "IX_users_RoleId",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "FullName",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "RoleId",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "xmin",
                schema: "identity",
                table: "users");
        }
    }
}
