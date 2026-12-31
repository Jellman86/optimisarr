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
            migrationBuilder.AddColumn<string>(
                name: "SuperResolutionCapabilitiesJson",
                table: "Workers",
                type: "TEXT",
                maxLength: 16384,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Workers_SuperResolutionCapabilities",
                table: "Workers",
                sql: "\"SuperResolutionCapabilitiesJson\" IS NULL OR\n(length(\"SuperResolutionCapabilitiesJson\") <= 16384 AND json_valid(\"SuperResolutionCapabilitiesJson\"))");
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
