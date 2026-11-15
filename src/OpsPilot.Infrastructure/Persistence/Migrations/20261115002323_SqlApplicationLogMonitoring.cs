using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SqlApplicationLogMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Incidents_Origin",
                table: "Incidents");

            migrationBuilder.CreateTable(
                name: "SqlLogSources",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ScopeId = table.Column<long>(type: "bigint", nullable: false),
                    ServiceId = table.Column<long>(type: "bigint", nullable: false),
                    Adapter = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Baseline = table.Column<int>(type: "int", nullable: true),
                    Checkpoint = table.Column<int>(type: "int", nullable: true),
                    LastAttemptUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastSuccessUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Owner = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    LeaseUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Fence = table.Column<long>(type: "bigint", nullable: false),
                    Settings_BatchSize = table.Column<int>(type: "int", nullable: false),
                    Settings_DetectErrors = table.Column<bool>(type: "bit", nullable: false),
                    Settings_Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Settings_Overlap = table.Column<int>(type: "int", nullable: false),
                    Settings_PollSeconds = table.Column<int>(type: "int", nullable: false),
                    Settings_Threshold = table.Column<int>(type: "int", nullable: false),
                    Settings_TimeZone = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    Settings_WindowSeconds = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SqlLogSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SqlLogSources_ApplicationEnvironments_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_SqlLogSources_ServiceRegistrations_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "ServiceRegistrations",
                        principalColumn: "ServiceRegistrationId");
                });

            migrationBuilder.CreateTable(
                name: "ProcessedSqlLogs",
                columns: table => new
                {
                    SourceId = table.Column<long>(type: "bigint", nullable: false),
                    LogId = table.Column<int>(type: "int", nullable: false),
                    LoggedOnDate = table.Column<DateTime>(type: "datetime", nullable: true),
                    ObservedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Level = table.Column<int>(type: "int", nullable: false),
                    EventName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Historical = table.Column<bool>(type: "bit", nullable: false),
                    CollectorAcceptedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedSqlLogs", x => new { x.SourceId, x.LogId });
                    table.ForeignKey(
                        name: "FK_ProcessedSqlLogs_SqlLogSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "SqlLogSources",
                        principalColumn: "Id");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Incidents_Origin",
                table: "Incidents",
                sql: "([Origin] = 0 AND [Rule] IS NULL AND [Fingerprint] IS NULL) OR ([Origin] = 1 AND [Rule] BETWEEN 1 AND 4 AND [Rule] IS NOT NULL AND [Fingerprint] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedSqlLogs_SourceId_CollectorAcceptedUtc_LogId",
                table: "ProcessedSqlLogs",
                columns: new[] { "SourceId", "CollectorAcceptedUtc", "LogId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedSqlLogs_SourceId_Level_ObservedUtc",
                table: "ProcessedSqlLogs",
                columns: new[] { "SourceId", "Level", "ObservedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_Adapter",
                table: "SqlLogSources",
                column: "Adapter",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_ScopeId",
                table: "SqlLogSources",
                column: "ScopeId");

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_ServiceId",
                table: "SqlLogSources",
                column: "ServiceId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProcessedSqlLogs");

            migrationBuilder.DropTable(
                name: "SqlLogSources");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Incidents_Origin",
                table: "Incidents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Incidents_Origin",
                table: "Incidents",
                sql: "([Origin] = 0 AND [Rule] IS NULL AND [Fingerprint] IS NULL) OR ([Origin] = 1 AND [Rule] BETWEEN 1 AND 3 AND [Rule] IS NOT NULL AND [Fingerprint] IS NOT NULL)");
        }
    }
}
