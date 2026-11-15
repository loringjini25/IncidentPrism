using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MonitoredServiceRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServiceRegistrations",
                columns: table => new
                {
                    ServiceRegistrationId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ApplicationEnvironmentId = table.Column<long>(type: "bigint", nullable: false),
                    Namespace = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CredentialHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceRegistrations", x => x.ServiceRegistrationId);
                    table.ForeignKey(
                        name: "FK_ServiceRegistrations_ApplicationEnvironments_ApplicationEnvironmentId",
                        column: x => x.ApplicationEnvironmentId,
                        principalTable: "ApplicationEnvironments",
                        principalColumn: "ApplicationEnvironmentId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceRegistrations_ApplicationEnvironmentId_Namespace_Name",
                table: "ServiceRegistrations",
                columns: new[] { "ApplicationEnvironmentId", "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServiceRegistrations_CredentialHash",
                table: "ServiceRegistrations",
                column: "CredentialHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServiceRegistrations");
        }
    }
}
