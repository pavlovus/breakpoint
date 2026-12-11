using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slowshop.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeedCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Demo catalog: 50 categories, 10 000 products, generated set-based in one round trip
            // (deterministic: same data in every environment, so runs are comparable).
            migrationBuilder.Sql("""
                SET IDENTITY_INSERT [Categories] ON;
                WITH n AS (SELECT TOP (50) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects)
                INSERT INTO [Categories] ([Id], [Name])
                SELECT i, CONCAT(CHOOSE((i - 1) % 10 + 1, N'Home', N'Garden', N'Office', N'Kitchen', N'Outdoor',
                                        N'Kids', N'Sports', N'Audio', N'Travel', N'Pets'), N' ', (i - 1) / 10 + 1)
                FROM n;
                SET IDENTITY_INSERT [Categories] OFF;
                """);

            migrationBuilder.Sql("""
                WITH n AS (
                    SELECT TOP (10000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
                    FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT INTO [Products] ([CategoryId], [Name], [Description], [Price], [CreatedAt])
                SELECT
                    (i - 1) % 50 + 1,
                    CONCAT(w.Adjective, N' ', w.Noun, N' ', i),
                    CONCAT(N'The ', LOWER(w.Adjective), N' ', LOWER(w.Noun), N' made of ', w.Material, N'. ',
                           REPLICATE(N'Designed for everyday use, easy to clean and built to last. ', 6),
                           N'Model ', i, N'.'),
                    CAST(1 + (i * 37 % 19900) / 100.0 AS decimal(10, 2)),
                    DATEADD(MINUTE, -i, CAST('2026-12-01T00:00:00+00:00' AS datetimeoffset))
                FROM n
                CROSS APPLY (SELECT
                    CHOOSE(i % 8 + 1, N'Ergonomic', N'Compact', N'Wireless', N'Vintage', N'Rugged', N'Smart',
                           N'Classic', N'Portable') AS Adjective,
                    CHOOSE(i % 12 + 1, N'Chair', N'Lamp', N'Kettle', N'Backpack', N'Speaker', N'Desk', N'Bottle',
                           N'Jacket', N'Blender', N'Tent', N'Headphones', N'Clock') AS Noun,
                    CHOOSE(i % 5 + 1, N'oak', N'steel', N'recycled plastic', N'bamboo', N'aluminium') AS Material) w;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM [OrderLines];
                DELETE FROM [Orders];
                DELETE FROM [Products];
                DELETE FROM [Categories];
                """);
        }
    }
}
