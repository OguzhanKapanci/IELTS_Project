using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddMockExams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MockExamId",
                table: "TestAttempts",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MockExams",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MockExams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MockExams_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TestAttempts_MockExamId",
                table: "TestAttempts",
                column: "MockExamId");

            migrationBuilder.CreateIndex(
                name: "IX_MockExams_UserId",
                table: "MockExams",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_TestAttempts_MockExams_MockExamId",
                table: "TestAttempts",
                column: "MockExamId",
                principalTable: "MockExams",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TestAttempts_MockExams_MockExamId",
                table: "TestAttempts");

            migrationBuilder.DropTable(
                name: "MockExams");

            migrationBuilder.DropIndex(
                name: "IX_TestAttempts_MockExamId",
                table: "TestAttempts");

            migrationBuilder.DropColumn(
                name: "MockExamId",
                table: "TestAttempts");
        }
    }
}
