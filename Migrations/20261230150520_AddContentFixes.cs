using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddContentFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "HiddenAt",
                table: "ExamTests",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ContentFixes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExamPassageId = table.Column<int>(type: "int", nullable: false),
                    Path = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    OldJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    NewJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Context = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentFixes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContentFixes_ExamPassages_ExamPassageId",
                        column: x => x.ExamPassageId,
                        principalTable: "ExamPassages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SiteAnnouncements",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Text = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteAnnouncements", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContentFixes_ExamPassageId_Path",
                table: "ContentFixes",
                columns: new[] { "ExamPassageId", "Path" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContentFixes");

            migrationBuilder.DropTable(
                name: "SiteAnnouncements");

            migrationBuilder.DropColumn(
                name: "HiddenAt",
                table: "ExamTests");
        }
    }
}
