using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RegistryAccessAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Roles",
                columns: table => new
                {
                    RoleId = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Roles", x => x.RoleId);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    UserId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Issuer = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Subject = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, collation: "Latin1_General_100_BIN2"),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DisabledUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "ApplicationAccessGrants",
                columns: table => new
                {
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicationEnvironmentId = table.Column<long>(type: "bigint", nullable: false),
                    RoleId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationAccessGrants", x => new { x.UserId, x.ApplicationEnvironmentId, x.RoleId });
                    table.CheckConstraint("CK_ApplicationAccessGrants_ScopedRole", "[RoleId] IN (2, 3)");
                    table.ForeignKey(
                        name: "FK_ApplicationAccessGrants_ApplicationEnvironments_ApplicationEnvironmentId",
                        column: x => x.ApplicationEnvironmentId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_ApplicationAccessGrants_Roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Roles",
                        principalColumn: "RoleId");
                    table.ForeignKey(
                        name: "FK_ApplicationAccessGrants_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "AuditRecords",
                columns: table => new
                {
                    AuditId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ActorUserId = table.Column<long>(type: "bigint", nullable: true),
                    ApplicationEnvironmentId = table.Column<long>(type: "bigint", nullable: true),
                    RoleId = table.Column<int>(type: "int", nullable: true),
                    Action = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ResourceType = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    ResourceId = table.Column<long>(type: "bigint", nullable: false),
                    Outcome = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditRecords", x => x.AuditId);
                    table.ForeignKey(
                        name: "FK_AuditRecords_ApplicationEnvironments_ApplicationEnvironmentId",
                        column: x => x.ApplicationEnvironmentId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                    table.ForeignKey(
                        name: "FK_AuditRecords_Roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Roles",
                        principalColumn: "RoleId");
                    table.ForeignKey(
                        name: "FK_AuditRecords_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "UserRoles",
                columns: table => new
                {
                    UserId = table.Column<long>(type: "bigint", nullable: false),
                    RoleId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserRoles", x => new { x.UserId, x.RoleId });
                    table.CheckConstraint("CK_UserRoles_Admin", "[RoleId] = 1");
                    table.ForeignKey(
                        name: "FK_UserRoles_Roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Roles",
                        principalColumn: "RoleId");
                    table.ForeignKey(
                        name: "FK_UserRoles_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.InsertData(
                table: "Roles",
                columns: new[] { "RoleId", "Code" },
                values: new object[,]
                {
                    { 1, "Admin" },
                    { 2, "Viewer" },
                    { 3, "Responder" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAccessGrants_ApplicationEnvironmentId_UserId",
                table: "ApplicationAccessGrants",
                columns: new[] { "ApplicationEnvironmentId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAccessGrants_RoleId",
                table: "ApplicationAccessGrants",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_ActorUserId_OccurredUtc",
                table: "AuditRecords",
                columns: new[] { "ActorUserId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_ApplicationEnvironmentId_OccurredUtc",
                table: "AuditRecords",
                columns: new[] { "ApplicationEnvironmentId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_RoleId",
                table: "AuditRecords",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_Code",
                table: "Roles",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserRoles_RoleId",
                table: "UserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Issuer_Subject",
                table: "Users",
                columns: new[] { "Issuer", "Subject" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApplicationAccessGrants");

            migrationBuilder.DropTable(
                name: "AuditRecords");

            migrationBuilder.DropTable(
                name: "UserRoles");

            migrationBuilder.DropTable(
                name: "Roles");

            migrationBuilder.DropTable(
                name: "Users");
        }
    }
}
