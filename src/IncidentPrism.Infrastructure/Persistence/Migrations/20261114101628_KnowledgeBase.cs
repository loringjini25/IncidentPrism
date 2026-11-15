using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KnowledgeBase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "KnowledgeChunkId",
                table: "AiRunEvidence",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "KnowledgeDocuments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ScopeId = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    IncidentId = table.Column<long>(type: "bigint", nullable: true),
                    AllowFixtureAnalysis = table.Column<bool>(type: "bit", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CurrentVersion = table.Column<int>(type: "int", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeDocuments", x => x.Id);
                    table.CheckConstraint("CK_KnowledgeDocuments_State", "[State] BETWEEN 0 AND 2 AND (([Type] = 0 AND [IncidentId] IS NULL) OR ([Type] = 1 AND [IncidentId] IS NOT NULL)) AND ([State] <> 1 OR [CurrentVersion] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_KnowledgeDocuments_ApplicationEnvironments_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_KnowledgeDocuments_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_KnowledgeDocuments_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "KnowledgeIndexes",
                columns: table => new
                {
                    ScopeId = table.Column<long>(type: "bigint", nullable: false),
                    ActiveModel = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeIndexes", x => x.ScopeId);
                    table.ForeignKey(
                        name: "FK_KnowledgeIndexes_ApplicationEnvironments_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                });

            migrationBuilder.CreateTable(
                name: "DocumentVersions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentId = table.Column<long>(type: "bigint", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    Markdown = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Hash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    PublishedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RetiredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ApprovedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentVersions", x => x.Id);
                    table.CheckConstraint("CK_DocumentVersions_State", "([State] = 0 AND [PublishedUtc] IS NULL AND [ApprovedBy] IS NULL AND [RetiredUtc] IS NULL) OR ([State] = 1 AND [PublishedUtc] IS NOT NULL AND [ApprovedBy] IS NOT NULL AND [RetiredUtc] IS NULL) OR ([State] = 2 AND [PublishedUtc] IS NOT NULL AND [ApprovedBy] IS NOT NULL AND [RetiredUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_DocumentVersions_KnowledgeDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "KnowledgeDocuments",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_DocumentVersions_Users_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "DocumentChunks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VersionId = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Heading = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(1600)", maxLength: 1600, nullable: false),
                    Hash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Terms = table.Column<string>(type: "varchar(1600)", unicode: false, maxLength: 1600, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentChunks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentChunks_DocumentVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "DocumentVersions",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "KnowledgeEmbeddings",
                columns: table => new
                {
                    ChunkId = table.Column<long>(type: "bigint", nullable: false),
                    Model = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Provider = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Dimensions = table.Column<int>(type: "int", nullable: false),
                    Vector = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    GeneratedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeEmbeddings", x => new { x.ChunkId, x.Model });
                    table.CheckConstraint("CK_KnowledgeEmbeddings_Vector", "[Dimensions] BETWEEN 1 AND 2048 AND DATALENGTH([Vector]) = 4 * [Dimensions]");
                    table.ForeignKey(
                        name: "FK_KnowledgeEmbeddings_DocumentChunks_ChunkId",
                        column: x => x.ChunkId,
                        principalTable: "DocumentChunks",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiRunEvidence_KnowledgeChunkId",
                table: "AiRunEvidence",
                column: "KnowledgeChunkId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_VersionId_Hash",
                table: "DocumentChunks",
                columns: new[] { "VersionId", "Hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_VersionId_Ordinal",
                table: "DocumentChunks",
                columns: new[] { "VersionId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentVersions_ApprovedBy",
                table: "DocumentVersions",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentVersions_DocumentId",
                table: "DocumentVersions",
                column: "DocumentId",
                unique: true,
                filter: "[State] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentVersions_DocumentId_Hash",
                table: "DocumentVersions",
                columns: new[] { "DocumentId", "Hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentVersions_DocumentId_Number",
                table: "DocumentVersions",
                columns: new[] { "DocumentId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_CreatedBy",
                table: "KnowledgeDocuments",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_IncidentId",
                table: "KnowledgeDocuments",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_ScopeId_IncidentId",
                table: "KnowledgeDocuments",
                columns: new[] { "ScopeId", "IncidentId" },
                unique: true,
                filter: "[IncidentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_ScopeId_State_UpdatedUtc",
                table: "KnowledgeDocuments",
                columns: new[] { "ScopeId", "State", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_ScopeId_Type_Source",
                table: "KnowledgeDocuments",
                columns: new[] { "ScopeId", "Type", "Source" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AiRunEvidence_DocumentChunks_KnowledgeChunkId",
                table: "AiRunEvidence",
                column: "KnowledgeChunkId",
                principalTable: "DocumentChunks",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AiRunEvidence_DocumentChunks_KnowledgeChunkId",
                table: "AiRunEvidence");

            migrationBuilder.DropTable(
                name: "KnowledgeEmbeddings");

            migrationBuilder.DropTable(
                name: "KnowledgeIndexes");

            migrationBuilder.DropTable(
                name: "DocumentChunks");

            migrationBuilder.DropTable(
                name: "DocumentVersions");

            migrationBuilder.DropTable(
                name: "KnowledgeDocuments");

            migrationBuilder.DropIndex(
                name: "IX_AiRunEvidence_KnowledgeChunkId",
                table: "AiRunEvidence");

            migrationBuilder.DropColumn(
                name: "KnowledgeChunkId",
                table: "AiRunEvidence");
        }
    }
}
