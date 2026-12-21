using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Optimisarr.Data.Migrations
{
    /// <summary>
    /// Removes saved diagnostic captures now that every job has its own log file.
    /// Leaves the three empty tables intact for one release so rolling back to 0.2.30
    /// does not break worker check-ins that still query them.
    /// </summary>
    public partial class ClearDiagnosticCaptures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"DiagnosticEvents\";");
            migrationBuilder.Sql("DELETE FROM \"DiagnosticWorkerReceipts\";");
            migrationBuilder.Sql("DELETE FROM \"DiagnosticCaptureSessions\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removed temporary captures cannot be recreated; the schema itself is unchanged.
        }
    }
}
