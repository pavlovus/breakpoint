using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Breakpoint.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRunSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Verdict",
                table: "Runs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            // Runs that ended before verdicts existed: every end but Completed is Inconclusive (FR-08 AC2).
            // A completed one gets its Passed/Failed when its report is first read.
            migrationBuilder.Sql("UPDATE [Runs] SET [Verdict] = N'Inconclusive' WHERE [Status] IN (N'Failed', N'Cancelled', N'TimedOut');");

            migrationBuilder.CreateTable(
                name: "RunSummaries",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormatVersion = table.Column<int>(type: "int", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunSummaries", x => x.RunId);
                    table.CheckConstraint("CK_RunSummaries_Summary_IsJson", "ISJSON([Summary]) = 1");
                    table.ForeignKey(
                        name: "FK_RunSummaries_Runs_RunId",
                        column: x => x.RunId,
                        principalTable: "Runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RunSummaries");

            migrationBuilder.DropColumn(
                name: "Verdict",
                table: "Runs");
        }
    }
}
