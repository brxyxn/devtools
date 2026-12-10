using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevTools.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCaptureStopResolution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StopResolution",
                table: "CaptureMessage",
                type: "TEXT",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StopResolution",
                table: "CaptureMessage");
        }
    }
}
