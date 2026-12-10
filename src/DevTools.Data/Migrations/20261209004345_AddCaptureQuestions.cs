using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevTools.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCaptureQuestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AnswersJson",
                table: "CaptureMessage",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuestionsJson",
                table: "CaptureMessage",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AnswersJson",
                table: "CaptureMessage");

            migrationBuilder.DropColumn(
                name: "QuestionsJson",
                table: "CaptureMessage");
        }
    }
}
