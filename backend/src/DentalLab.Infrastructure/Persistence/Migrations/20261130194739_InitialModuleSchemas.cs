using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DentalLab.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Creates one schema per module (ADR 0002), owned by the application user that runs the
    /// migration. Tables arrive with the tasks that introduce entities.
    /// </summary>
    public partial class InitialModuleSchemas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var schema in DbSchemas.Modules)
            {
                migrationBuilder.EnsureSchema(schema);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var schema in DbSchemas.Modules.Reverse())
            {
                migrationBuilder.DropSchema(schema);
            }
        }
    }
}
