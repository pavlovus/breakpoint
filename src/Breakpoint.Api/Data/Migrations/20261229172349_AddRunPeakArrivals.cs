using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Breakpoint.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRunPeakArrivals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PeakArrivalsPerSecond",
                table: "Runs",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PeakArrivalsPerSecond",
                table: "Runs");
        }
    }
}
