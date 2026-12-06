using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IELTS_Project.Migrations
{
    /// <inheritdoc />
    public partial class AddVocabularyExampleTr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExampleTr",
                table: "VocabularyEntries",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExampleTr",
                table: "VocabularyEntries");
        }
    }
}
