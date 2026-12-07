using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddWordListsAndGame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WordGameProgress",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    TermKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Correct = table.Column<int>(type: "int", nullable: false),
                    Wrong = table.Column<int>(type: "int", nullable: false),
                    RetiredAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastAnsweredAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WordGameProgress", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WordGameProgress_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WordListItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Topic = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Term = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    TermKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Meaning = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PartOfSpeech = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Level = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    Synonyms = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Example = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ExampleTr = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Order = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WordListItems", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WordGameProgress_UserId_TermKey",
                table: "WordGameProgress",
                columns: new[] { "UserId", "TermKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WordListItems_Kind_Topic_TermKey",
                table: "WordListItems",
                columns: new[] { "Kind", "Topic", "TermKey" },
                unique: true,
                filter: "[Topic] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WordGameProgress");

            migrationBuilder.DropTable(
                name: "WordListItems");
        }
    }
}
