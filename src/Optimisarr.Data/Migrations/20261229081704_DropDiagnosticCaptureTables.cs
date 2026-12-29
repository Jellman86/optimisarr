using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Optimisarr.Data.Migrations
{
    /// <summary>
    /// Drops the empty diagnostic capture tables retained during 0.2.31 for single-release
    /// rollback compatibility with 0.2.30 (#677).
    /// </summary>
    public partial class DropDiagnosticCaptureTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS \"DiagnosticEvents\";");
            migrationBuilder.Sql("DROP TABLE IF EXISTS \"DiagnosticWorkerReceipts\";");
            migrationBuilder.Sql("DROP TABLE IF EXISTS \"DiagnosticCaptureSessions\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DiagnosticCaptureSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BytesStored = table.Column<long>(type: "INTEGER", nullable: false),
                    EventLimitReached = table.Column<bool>(type: "INTEGER", nullable: false),
                    EventsStored = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    FailureRetentionDays = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 30),
                    HasFailure = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludePaths = table.Column<bool>(type: "INTEGER", nullable: false),
                    MaximumBytes = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 4194304L),
                    PersistAcrossRestart = table.Column<bool>(type: "INTEGER", nullable: false),
                    Pinned = table.Column<bool>(type: "INTEGER", nullable: false),
                    RetentionDays = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 7),
                    ScopedJobId = table.Column<int>(type: "INTEGER", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    StoppedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagnosticCaptureSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiagnosticEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    CurrentStatus = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    DetailsJson = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    InstanceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    LeaseId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    PreviousStatus = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    ReasonCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false, defaultValue: "Server"),
                    SourceSequence = table.Column<long>(type: "INTEGER", nullable: true),
                    WorkerId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagnosticEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiagnosticEvents_DiagnosticCaptureSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "DiagnosticCaptureSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiagnosticWorkerReceipts",
                columns: table => new
                {
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkerId = table.Column<int>(type: "INTEGER", nullable: false),
                    DroppedEvents = table.Column<long>(type: "INTEGER", nullable: false),
                    FinalUploadAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastUploadAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagnosticWorkerReceipts", x => new { x.SessionId, x.WorkerId });
                    table.ForeignKey(
                        name: "FK_DiagnosticWorkerReceipts_DiagnosticCaptureSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "DiagnosticCaptureSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiagnosticCaptureSessions_StartedAt",
                table: "DiagnosticCaptureSessions",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DiagnosticEvents_SessionId_JobId_Id",
                table: "DiagnosticEvents",
                columns: new[] { "SessionId", "JobId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_DiagnosticEvents_SessionId_WorkerId_InstanceId_SourceSequence",
                table: "DiagnosticEvents",
                columns: new[] { "SessionId", "WorkerId", "InstanceId", "SourceSequence" },
                unique: true);
        }
    }
}
