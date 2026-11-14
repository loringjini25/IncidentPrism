using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AiIncidentAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiInvestigationRuns",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    RequesterId = table.Column<long>(type: "bigint", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Provider = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Model = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    PromptVersion = table.Column<int>(type: "int", nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    RequestedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Owner = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    ReservedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ChargedTokens = table.Column<int>(type: "int", nullable: false),
                    InputTokens = table.Column<int>(type: "int", nullable: true),
                    OutputTokens = table.Column<int>(type: "int", nullable: true),
                    ProviderMs = table.Column<long>(type: "bigint", nullable: true),
                    PricingVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    EstimatedUsd = table.Column<decimal>(type: "decimal(14,8)", precision: 14, scale: 8, nullable: true),
                    Failure = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    ReportJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiInvestigationRuns", x => x.Id);
                    table.CheckConstraint("CK_AiInvestigationRuns_Report", "([Status] = 2 AND [ReportJson] IS NOT NULL) OR ([Status] <> 2 AND [ReportJson] IS NULL)");
                    table.CheckConstraint("CK_AiInvestigationRuns_State", "[Status] BETWEEN 0 AND 4 AND ([Status] = 1 AND [Owner] IS NOT NULL AND [LeaseUntilUtc] IS NOT NULL OR [Status] <> 1 AND [Owner] IS NULL AND [LeaseUntilUtc] IS NULL)");
                    table.CheckConstraint("CK_AiInvestigationRuns_Usage", "[Attempts] BETWEEN 0 AND 2 AND [ChargedTokens] >= 0");
                    table.ForeignKey(
                        name: "FK_AiInvestigationRuns_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AiInvestigationRuns_Users_RequesterId",
                        column: x => x.RequesterId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "AiRunEvidence",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    CitationId = table.Column<string>(type: "varchar(4)", unicode: false, maxLength: 4, nullable: false),
                    SourceScopeId = table.Column<long>(type: "bigint", nullable: false),
                    EvidenceReferenceId = table.Column<long>(type: "bigint", nullable: true),
                    TimelineId = table.Column<long>(type: "bigint", nullable: true),
                    Kind = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Text = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ObservedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EventId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    TraceId = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiRunEvidence", x => new { x.RunId, x.CitationId });
                    table.ForeignKey(
                        name: "FK_AiRunEvidence_AiInvestigationRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "AiInvestigationRuns",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AiRunEvidence_ApplicationEnvironments_SourceScopeId",
                        column: x => x.SourceScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_AiRunEvidence_IncidentEvents_TimelineId",
                        column: x => x.TimelineId,
                        principalTable: "IncidentEvents",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AiRunEvidence_IncidentEvidenceReferences_EvidenceReferenceId",
                        column: x => x.EvidenceReferenceId,
                        principalTable: "IncidentEvidenceReferences",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiInvestigationRuns_IncidentId_Id",
                table: "AiInvestigationRuns",
                columns: new[] { "IncidentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiInvestigationRuns_RequesterId_IncidentId_IdempotencyKey",
                table: "AiInvestigationRuns",
                columns: new[] { "RequesterId", "IncidentId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiInvestigationRuns_RequesterId_RequestedUtc",
                table: "AiInvestigationRuns",
                columns: new[] { "RequesterId", "RequestedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiInvestigationRuns_ReservedUtc",
                table: "AiInvestigationRuns",
                column: "ReservedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AiInvestigationRuns_Status_LeaseUntilUtc_Id",
                table: "AiInvestigationRuns",
                columns: new[] { "Status", "LeaseUntilUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_EvidenceReferenceId",
                table: "AiRunEvidence",
                column: "EvidenceReferenceId");

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_SourceScopeId",
                table: "AiRunEvidence",
                column: "SourceScopeId");

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_TimelineId",
                table: "AiRunEvidence",
                column: "TimelineId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiRunEvidence");

            migrationBuilder.DropTable(
                name: "AiInvestigationRuns");
        }
    }
}
