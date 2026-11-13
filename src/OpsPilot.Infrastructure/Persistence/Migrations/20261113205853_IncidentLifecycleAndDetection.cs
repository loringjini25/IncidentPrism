using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IncidentLifecycleAndDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DetectionProgress",
                columns: table => new
                {
                    ScopeId = table.Column<long>(type: "bigint", nullable: false),
                    Rule = table.Column<int>(type: "int", nullable: false),
                    RuleVersion = table.Column<int>(type: "int", nullable: false),
                    WatermarkUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastWindowStartUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastSuccessUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Owner = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    LeaseUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Fence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DetectionProgress", x => new { x.ScopeId, x.Rule });
                    table.ForeignKey(
                        name: "FK_DetectionProgress_ApplicationEnvironments_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                });

            migrationBuilder.CreateTable(
                name: "DetectionRuleOverrides",
                columns: table => new
                {
                    Rule = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DetectionRuleOverrides", x => x.Rule);
                    table.CheckConstraint("CK_DetectionRuleOverrides_Rule", "[Rule] BETWEEN 1 AND 3");
                });

            migrationBuilder.CreateTable(
                name: "Incidents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ScopeId = table.Column<long>(type: "bigint", nullable: false),
                    ServiceId = table.Column<long>(type: "bigint", nullable: true),
                    AssignedUserId = table.Column<long>(type: "bigint", nullable: true),
                    Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Origin = table.Column<int>(type: "int", nullable: false),
                    Rule = table.Column<int>(type: "int", nullable: true),
                    Fingerprint = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    OpenedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Incidents", x => x.Id);
                    table.CheckConstraint("CK_Incidents_Origin", "([Origin] = 0 AND [Rule] IS NULL AND [Fingerprint] IS NULL) OR ([Origin] = 1 AND [Rule] BETWEEN 1 AND 3 AND [Rule] IS NOT NULL AND [Fingerprint] IS NOT NULL)");
                    table.CheckConstraint("CK_Incidents_Resolution", "([Status] = 3 AND [ResolvedUtc] IS NOT NULL) OR ([Status] <> 3 AND [ResolvedUtc] IS NULL)");
                    table.CheckConstraint("CK_Incidents_StatusSeverity", "[Status] BETWEEN 0 AND 3 AND [Severity] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_Incidents_ApplicationEnvironments_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_Incidents_ServiceRegistrations_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "ServiceRegistrations",
                        principalColumn: "ServiceRegistrationId");
                    table.ForeignKey(
                        name: "FK_Incidents_Users_AssignedUserId",
                        column: x => x.AssignedUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "IncidentEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<long>(type: "bigint", nullable: true),
                    AssignedUserId = table.Column<long>(type: "bigint", nullable: true),
                    Kind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    OccurrenceKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentEvents_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_IncidentEvents_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_IncidentEvents_Users_AssignedUserId",
                        column: x => x.AssignedUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "IncidentEvidenceReferences",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    SourceScopeId = table.Column<long>(type: "bigint", nullable: false),
                    Provider = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Signal = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    SourceId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ObservedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TraceId = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    SpanId = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    Excerpt = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentEvidenceReferences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentEvidenceReferences_ApplicationEnvironments_SourceScopeId",
                        column: x => x.SourceScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_IncidentEvidenceReferences_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "IncidentStatusHistory",
                columns: table => new
                {
                    IncidentEventId = table.Column<long>(type: "bigint", nullable: false),
                    From = table.Column<int>(type: "int", nullable: true),
                    To = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentStatusHistory", x => x.IncidentEventId);
                    table.CheckConstraint("CK_IncidentStatusHistory_Status", "([From] IS NULL OR [From] BETWEEN 0 AND 3) AND [To] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_IncidentStatusHistory_IncidentEvents_IncidentEventId",
                        column: x => x.IncidentEventId,
                        principalTable: "IncidentEvents",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvents_ActorId",
                table: "IncidentEvents",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvents_AssignedUserId",
                table: "IncidentEvents",
                column: "AssignedUserId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvents_IncidentId_Id",
                table: "IncidentEvents",
                columns: new[] { "IncidentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvents_OccurrenceKey",
                table: "IncidentEvents",
                column: "OccurrenceKey",
                unique: true,
                filter: "[OccurrenceKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvidenceReferences_IncidentId_Id",
                table: "IncidentEvidenceReferences",
                columns: new[] { "IncidentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvidenceReferences_IncidentId_SourceScopeId_Provider_Signal_SourceId",
                table: "IncidentEvidenceReferences",
                columns: new[] { "IncidentId", "SourceScopeId", "Provider", "Signal", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentEvidenceReferences_SourceScopeId",
                table: "IncidentEvidenceReferences",
                column: "SourceScopeId");

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_AssignedUserId_Status_UpdatedUtc",
                table: "Incidents",
                columns: new[] { "AssignedUserId", "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_ScopeId_Rule_Fingerprint",
                table: "Incidents",
                columns: new[] { "ScopeId", "Rule", "Fingerprint" },
                unique: true,
                filter: "[Status] <> 3 AND [Origin] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_ScopeId_Status_UpdatedUtc",
                table: "Incidents",
                columns: new[] { "ScopeId", "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_ScopeId_UpdatedUtc",
                table: "Incidents",
                columns: new[] { "ScopeId", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_ServiceId",
                table: "Incidents",
                column: "ServiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DetectionProgress");

            migrationBuilder.DropTable(
                name: "DetectionRuleOverrides");

            migrationBuilder.DropTable(
                name: "IncidentEvidenceReferences");

            migrationBuilder.DropTable(
                name: "IncidentStatusHistory");

            migrationBuilder.DropTable(
                name: "IncidentEvents");

            migrationBuilder.DropTable(
                name: "Incidents");
        }
    }
}
