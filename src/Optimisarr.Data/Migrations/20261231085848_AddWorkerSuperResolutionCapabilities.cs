using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Optimisarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkerSuperResolutionCapabilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Added with its constraint in one statement. EF adds them apart, and SQLite then rebuilds the
            // whole table outside a transaction: a server stopped halfway could not start again.
            migrationBuilder.Sql("""
                ALTER TABLE "Workers" ADD COLUMN "SuperResolutionCapabilitiesJson" TEXT NULL
                CONSTRAINT "CK_Workers_SuperResolutionCapabilities" CHECK ("SuperResolutionCapabilitiesJson" IS NULL OR
                (length("SuperResolutionCapabilitiesJson") <= 16384 AND json_valid("SuperResolutionCapabilitiesJson")));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Workers_SuperResolutionCapabilities",
                table: "Workers");

            migrationBuilder.DropColumn(
                name: "SuperResolutionCapabilitiesJson",
                table: "Workers");
        }
    }
}
