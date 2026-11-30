using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddWritingSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Band",
                table: "TestAttempts",
                type: "float",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WritingSubmissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TestAttemptId = table.Column<int>(type: "int", nullable: false),
                    ExamPassageId = table.Column<int>(type: "int", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WordCount = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    GradingTries = table.Column<int>(type: "int", nullable: false),
                    TaskBand = table.Column<double>(type: "float", nullable: true),
                    CoherenceBand = table.Column<double>(type: "float", nullable: true),
                    LexicalBand = table.Column<double>(type: "float", nullable: true),
                    GrammarBand = table.Column<double>(type: "float", nullable: true),
                    Band = table.Column<double>(type: "float", nullable: true),
                    FeedbackJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Error = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    GradedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WritingSubmissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WritingSubmissions_ExamPassages_ExamPassageId",
                        column: x => x.ExamPassageId,
                        principalTable: "ExamPassages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WritingSubmissions_TestAttempts_TestAttemptId",
                        column: x => x.TestAttemptId,
                        principalTable: "TestAttempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WritingSubmissions_ExamPassageId",
                table: "WritingSubmissions",
                column: "ExamPassageId");

            migrationBuilder.CreateIndex(
                name: "IX_WritingSubmissions_TestAttemptId_ExamPassageId",
                table: "WritingSubmissions",
                columns: new[] { "TestAttemptId", "ExamPassageId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WritingSubmissions");

            migrationBuilder.DropColumn(
                name: "Band",
                table: "TestAttempts");
        }
    }
}
