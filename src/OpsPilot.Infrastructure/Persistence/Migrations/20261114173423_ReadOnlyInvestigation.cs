using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReadOnlyInvestigation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "HistoricalIncidentId",
                table: "AiRunEvidence",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ToolSequence",
                table: "AiRunEvidence",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Investigation",
                table: "AiInvestigationRuns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ProviderRequests",
                table: "AiInvestigationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Question",
                table: "AiInvestigationRuns",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InvestigationToolCalls",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Tool = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Arguments = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    StartedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Failure = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    EvidenceCount = table.Column<int>(type: "int", nullable: false),
                    Observations = table.Column<string>(type: "nvarchar(1400)", maxLength: 1400, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestigationToolCalls", x => new { x.RunId, x.Sequence });
                    table.CheckConstraint("CK_InvestigationToolCalls_Sequence", "[Sequence] BETWEEN 1 AND 6 AND [EvidenceCount] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_InvestigationToolCalls_AiInvestigationRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "AiInvestigationRuns",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_HistoricalIncidentId",
                table: "AiRunEvidence",
                column: "HistoricalIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_RunId_ToolSequence",
                table: "AiRunEvidence",
                columns: new[] { "RunId", "ToolSequence" });

            migrationBuilder.AddForeignKey(
                name: "FK_AiRunEvidence_Incidents_HistoricalIncidentId",
                table: "AiRunEvidence",
                column: "HistoricalIncidentId",
                principalTable: "Incidents",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AiRunEvidence_InvestigationToolCalls_RunId_ToolSequence",
                table: "AiRunEvidence",
                columns: new[] { "RunId", "ToolSequence" },
                principalTable: "InvestigationToolCalls",
                principalColumns: new[] { "RunId", "Sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AiRunEvidence_Incidents_HistoricalIncidentId",
                table: "AiRunEvidence");

            migrationBuilder.DropForeignKey(
                name: "FK_AiRunEvidence_InvestigationToolCalls_RunId_ToolSequence",
                table: "AiRunEvidence");

            migrationBuilder.DropTable(
                name: "InvestigationToolCalls");

            migrationBuilder.DropIndex(
                name: "IX_AiRunEvidence_HistoricalIncidentId",
                table: "AiRunEvidence");

            migrationBuilder.DropIndex(
                name: "IX_AiRunEvidence_RunId_ToolSequence",
                table: "AiRunEvidence");

            migrationBuilder.DropColumn(
                name: "HistoricalIncidentId",
                table: "AiRunEvidence");

            migrationBuilder.DropColumn(
                name: "ToolSequence",
                table: "AiRunEvidence");

            migrationBuilder.DropColumn(
                name: "Investigation",
                table: "AiInvestigationRuns");

            migrationBuilder.DropColumn(
                name: "ProviderRequests",
                table: "AiInvestigationRuns");

            migrationBuilder.DropColumn(
                name: "Question",
                table: "AiInvestigationRuns");
        }
    }
}
