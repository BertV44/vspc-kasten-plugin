using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VspcKastenPlugin.Kasten.Migrations
{
    /// <inheritdoc />
    public partial class ReadHistoryInitial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Reads",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ClusterId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReadAt = table.Column<string>(type: "TEXT", nullable: false),
                    Health = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Reasons = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    RunFailed = table.Column<int>(type: "INTEGER", nullable: true),
                    RunCompleted = table.Column<int>(type: "INTEGER", nullable: true),
                    RunSkipped = table.Column<int>(type: "INTEGER", nullable: true),
                    BackupFailed = table.Column<int>(type: "INTEGER", nullable: true),
                    BackupCompleted = table.Column<int>(type: "INTEGER", nullable: true),
                    BackupSkipped = table.Column<int>(type: "INTEGER", nullable: true),
                    ExportFailed = table.Column<int>(type: "INTEGER", nullable: true),
                    ExportCompleted = table.Column<int>(type: "INTEGER", nullable: true),
                    ExportSkipped = table.Column<int>(type: "INTEGER", nullable: true),
                    PolicyCount = table.Column<int>(type: "INTEGER", nullable: true),
                    PausedPolicyCount = table.Column<int>(type: "INTEGER", nullable: true),
                    K10Version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    HadSectionErrors = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reads", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Reads_ClusterId_ReadAt_Id",
                table: "Reads",
                columns: new[] { "ClusterId", "ReadAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Reads_ReadAt_Id",
                table: "Reads",
                columns: new[] { "ReadAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Reads");
        }
    }
}
