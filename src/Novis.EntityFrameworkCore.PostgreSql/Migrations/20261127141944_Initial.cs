using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Novis.EntityFrameworkCore.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "novis");

            migrationBuilder.CreateTable(
                name: "Counters",
                schema: "novis",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Value = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Counters", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "Events",
                schema: "novis",
                columns: table => new
                {
                    Position = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    JobName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "C"),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempt = table.Column<int>(type: "integer", nullable: true),
                    WorkerId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Outcome = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Events", x => x.Position);
                });

            migrationBuilder.CreateTable(
                name: "History",
                schema: "novis",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    JobName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Queue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Trigger = table.Column<int>(type: "integer", nullable: false),
                    ScheduledFor = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<int>(type: "integer", nullable: false),
                    WillRetry = table.Column<bool>(type: "boolean", nullable: false),
                    WorkerId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ErrorType = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ErrorDetails = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_History", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Jobs",
                schema: "novis",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Cron = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Queue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Overlap = table.Column<int>(type: "integer", nullable: false),
                    Misfire = table.Column<int>(type: "integer", nullable: false),
                    RetryMaxAttempts = table.Column<int>(type: "integer", nullable: false),
                    RetryInitialDelay = table.Column<long>(type: "bigint", nullable: false),
                    RetryBackoffMultiplier = table.Column<double>(type: "double precision", nullable: false),
                    RetryMaxDelay = table.Column<long>(type: "bigint", nullable: false),
                    Timeout = table.Column<long>(type: "bigint", nullable: true),
                    JobType = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsPaused = table.Column<bool>(type: "boolean", nullable: false),
                    NextRunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastScheduledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OverrideSetAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OverrideCron = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OverrideTimeZoneId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jobs", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "RunOutput",
                schema: "novis",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: true),
                    Category = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    Percent = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunOutput", x => x.Sequence);
                });

            migrationBuilder.CreateTable(
                name: "Runs",
                schema: "novis",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Queue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    Trigger = table.Column<int>(type: "integer", nullable: false),
                    ScheduledFor = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EnqueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    WorkerId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancellationRequested = table.Column<bool>(type: "boolean", nullable: false),
                    IsExclusive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Servers",
                schema: "novis",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    HostName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Roles = table.Column<int>(type: "integer", nullable: false),
                    Queues = table.Column<List<string>>(type: "text[]", nullable: false),
                    JobNames = table.Column<List<string>>(type: "text[]", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastHeartbeatAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Servers", x => x.Id);
                });

            migrationBuilder.InsertData(
                schema: "novis",
                table: "Counters",
                columns: new[] { "Name", "Value" },
                values: new object[] { "events", 0L });

            migrationBuilder.CreateIndex(
                name: "IX_Events_Timestamp",
                schema: "novis",
                table: "Events",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_History_Completed",
                schema: "novis",
                table: "History",
                columns: new[] { "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_History_Job",
                schema: "novis",
                table: "History",
                columns: new[] { "JobName", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_History_RunAttempt",
                schema: "novis",
                table: "History",
                columns: new[] { "RunId", "Attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_NextRunAt",
                schema: "novis",
                table: "Jobs",
                column: "NextRunAt");

            migrationBuilder.CreateIndex(
                name: "IX_RunOutput_Run",
                schema: "novis",
                table: "RunOutput",
                columns: new[] { "RunId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_RunOutput_Timestamp",
                schema: "novis",
                table: "RunOutput",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Claim",
                schema: "novis",
                table: "Runs",
                columns: new[] { "Status", "DueAt", "EnqueuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_JobName",
                schema: "novis",
                table: "Runs",
                column: "JobName");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Lease",
                schema: "novis",
                table: "Runs",
                columns: new[] { "Status", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "UX_Runs_ExclusiveJob",
                schema: "novis",
                table: "Runs",
                column: "JobName",
                unique: true,
                filter: "\"IsExclusive\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Counters",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "Events",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "History",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "Jobs",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "RunOutput",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "Runs",
                schema: "novis");

            migrationBuilder.DropTable(
                name: "Servers",
                schema: "novis");
        }
    }
}
