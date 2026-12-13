using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Breakpoint.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRunBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBaseline",
                table: "Runs",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Baseline",
                table: "Runs",
                column: "ScenarioId",
                unique: true,
                filter: "[IsBaseline] = 1 AND [ScenarioId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_Baseline",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "IsBaseline",
                table: "Runs");
        }
    }
}
