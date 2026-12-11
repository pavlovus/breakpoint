namespace Slowshop.Api.Data.Entities;

public sealed class Product
{
    public int Id { get; set; }

    public int CategoryId { get; set; }

    public Category? Category { get; set; }

    public required string Name { get; set; }

    /// <summary>Long text, deliberately NOT indexed: searching it with LIKE '%q%' scans the table.</summary>
    public required string Description { get; set; }

    public decimal Price { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
