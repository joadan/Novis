using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Novis.EntityFrameworkCore.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NovisCounters",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Value = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisCounters", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "NovisEvents",
                columns: table => new
                {
                    Position = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: true),
                    WorkerId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisEvents", x => x.Position);
                });

            migrationBuilder.CreateTable(
                name: "NovisHistory",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Queue = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledFor = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    WillRetry = table.Column<bool>(type: "INTEGER", nullable: false),
                    WorkerId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ErrorType = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", nullable: true),
                    ErrorDetails = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NovisJobs",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Cron = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Queue = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Overlap = table.Column<int>(type: "INTEGER", nullable: false),
                    Misfire = table.Column<int>(type: "INTEGER", nullable: false),
                    RetryMaxAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    RetryInitialDelay = table.Column<long>(type: "INTEGER", nullable: false),
                    RetryBackoffMultiplier = table.Column<double>(type: "REAL", nullable: false),
                    RetryMaxDelay = table.Column<long>(type: "INTEGER", nullable: false),
                    Timeout = table.Column<long>(type: "INTEGER", nullable: true),
                    JobType = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    IsPaused = table.Column<bool>(type: "INTEGER", nullable: false),
                    NextRunAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastScheduledAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    OverrideSetAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    OverrideCron = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    OverrideTimeZoneId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisJobs", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "NovisRunOutput",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: true),
                    Category = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Message = table.Column<string>(type: "TEXT", nullable: true),
                    Percent = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisRunOutput", x => x.Sequence);
                });

            migrationBuilder.CreateTable(
                name: "NovisRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Queue = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledFor = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EnqueuedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DueAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkerId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    LeaseId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CancellationRequested = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsExclusive = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NovisServers",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    HostName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Roles = table.Column<int>(type: "INTEGER", nullable: false),
                    Queues = table.Column<string>(type: "TEXT", nullable: false),
                    JobNames = table.Column<string>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastHeartbeatAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovisServers", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "NovisCounters",
                columns: new[] { "Name", "Value" },
                values: new object[] { "events", 0L });

            migrationBuilder.CreateIndex(
                name: "IX_Events_Timestamp",
                table: "NovisEvents",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_History_Completed",
                table: "NovisHistory",
                columns: new[] { "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_History_Job",
                table: "NovisHistory",
                columns: new[] { "JobName", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_History_RunAttempt",
                table: "NovisHistory",
                columns: new[] { "RunId", "Attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_NextRunAt",
                table: "NovisJobs",
                column: "NextRunAt");

            migrationBuilder.CreateIndex(
                name: "IX_RunOutput_Run",
                table: "NovisRunOutput",
                columns: new[] { "RunId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_RunOutput_Timestamp",
                table: "NovisRunOutput",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Claim",
                table: "NovisRuns",
                columns: new[] { "Status", "DueAt", "EnqueuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_JobName",
                table: "NovisRuns",
                column: "JobName");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Lease",
                table: "NovisRuns",
                columns: new[] { "Status", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "UX_Runs_ExclusiveJob",
                table: "NovisRuns",
                column: "JobName",
                unique: true,
                filter: "\"IsExclusive\" = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NovisCounters");

            migrationBuilder.DropTable(
                name: "NovisEvents");

            migrationBuilder.DropTable(
                name: "NovisHistory");

            migrationBuilder.DropTable(
                name: "NovisJobs");

            migrationBuilder.DropTable(
                name: "NovisRunOutput");

            migrationBuilder.DropTable(
                name: "NovisRuns");

            migrationBuilder.DropTable(
                name: "NovisServers");
        }
    }
}
