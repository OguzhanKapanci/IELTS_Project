using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionsRevisedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "QuestionsRevisedAt",
                table: "ExamPassages",
                type: "datetime2",
                nullable: true);

            // Bu sürümden hemen önce baştan yazılan Listening testleri (2, 3, 4, 5 ve 18): yeni sorular o gece içe aktarıldı.
            // Daha önce çözülmüş denemelerin cevapları eski sorulara ait.
            migrationBuilder.Sql(@"
                UPDATE p SET QuestionsRevisedAt = '2026-12-11T22:40:00'
                FROM ExamPassages p
                INNER JOIN ExamTests t ON t.Id = p.ExamTestId
                WHERE t.Skill = 'Listening'
                  AND t.Title IN ('Listening Test 2', 'Listening Test 3', 'Listening Test 4', 'Listening Test 5', 'Listening Test 18');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "QuestionsRevisedAt",
                table: "ExamPassages");
        }
    }
}
