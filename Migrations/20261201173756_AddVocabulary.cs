using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddVocabulary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VocabularyEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Term = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    TermKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Context = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    SourceTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SourceSkill = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    Meaning = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PartOfSpeech = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Definition = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Example = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Box = table.Column<int>(type: "int", nullable: false),
                    NextReviewAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VocabularyEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VocabularyEntries_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VocabularyEntries_UserId_NextReviewAt",
                table: "VocabularyEntries",
                columns: new[] { "UserId", "NextReviewAt" });

            migrationBuilder.CreateIndex(
                name: "IX_VocabularyEntries_UserId_TermKey",
                table: "VocabularyEntries",
                columns: new[] { "UserId", "TermKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VocabularyEntries");
        }
    }
}
