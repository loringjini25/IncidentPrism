using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpsPilot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DynamicSqlLogSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SqlLogSources_ServiceId",
                table: "SqlLogSources");

            migrationBuilder.AddColumn<string>(
                name: "BindingKey",
                table: "SqlLogSources",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InitialLogId",
                table: "SqlLogSources",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MappingJson",
                table: "SqlLogSources",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "SqlLogSources",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "SL_New Application Logs");

            migrationBuilder.AddColumn<DateTime>(
                name: "SourceTimestamp",
                table: "ProcessedSqlLogs",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_BindingKey",
                table: "SqlLogSources",
                column: "BindingKey",
                unique: true,
                filter: "[BindingKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_ServiceId",
                table: "SqlLogSources",
                column: "ServiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SqlLogSources_BindingKey",
                table: "SqlLogSources");

            migrationBuilder.DropIndex(
                name: "IX_SqlLogSources_ServiceId",
                table: "SqlLogSources");

            migrationBuilder.DropColumn(
                name: "BindingKey",
                table: "SqlLogSources");

            migrationBuilder.DropColumn(
                name: "InitialLogId",
                table: "SqlLogSources");

            migrationBuilder.DropColumn(
                name: "MappingJson",
                table: "SqlLogSources");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "SqlLogSources");

            migrationBuilder.DropColumn(
                name: "SourceTimestamp",
                table: "ProcessedSqlLogs");

            migrationBuilder.CreateIndex(
                name: "IX_SqlLogSources_ServiceId",
                table: "SqlLogSources",
                column: "ServiceId",
                unique: true);
        }
    }
}
