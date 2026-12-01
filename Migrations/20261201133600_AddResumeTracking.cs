using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddResumeTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AbandonedAt",
                table: "TestAttempts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DraftJson",
                table: "TestAttempts",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAt",
                table: "TestAttempts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UsedSeconds",
                table: "TestAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Bu sürümden önce başlamış, gönderilmemiş denemeler: süre eski kuraldaki gibi gerçek saatle sayılmış olsun
            // (aksi halde hepsi tam süreyle yeniden "devam et" olarak açılırdı)
            migrationBuilder.Sql(
                "UPDATE TestAttempts SET UsedSeconds = DATEDIFF(SECOND, StartedAt, SYSUTCDATETIME()) WHERE SubmittedAt IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AbandonedAt",
                table: "TestAttempts");

            migrationBuilder.DropColumn(
                name: "DraftJson",
                table: "TestAttempts");

            migrationBuilder.DropColumn(
                name: "LastSeenAt",
                table: "TestAttempts");

            migrationBuilder.DropColumn(
                name: "UsedSeconds",
                table: "TestAttempts");
        }
    }
}
