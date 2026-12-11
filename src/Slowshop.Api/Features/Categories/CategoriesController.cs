using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slowshop.Api.Data;
using Slowshop.Api.Features.Products;

namespace Slowshop.Api.Features.Categories;

public sealed record CategoryWithProducts(int Id, string Name, IReadOnlyList<ProductListItem> TopProducts);

[ApiController]
[Route("api/categories")]
public sealed class CategoriesController(ShopDbContext db) : ControllerBase
{
    private const int ProductsPerCategory = 5;

    /// <summary>
    /// Deliberate N+1: one query for the categories, then one more query per category (51 round trips).
    /// In App Insights this shows up as dozens of SQL dependency calls under one request.
    /// Fix: a single query with a window function / grouped projection.
    /// </summary>
    [HttpGet("with-products")]
    public async Task<ActionResult<IReadOnlyList<CategoryWithProducts>>> WithProducts(CancellationToken cancellationToken)
    {
        var categories = await db.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync(cancellationToken);

        var result = new List<CategoryWithProducts>(categories.Count);
        foreach (var category in categories)
        {
            var products = await db.Products
                .AsNoTracking()
                .Where(p => p.CategoryId == category.Id)
                .OrderBy(p => p.Id)
                .Take(ProductsPerCategory)
                .Select(p => new ProductListItem(p.Id, p.Name, p.Price, p.CategoryId))
                .ToListAsync(cancellationToken);
            result.Add(new CategoryWithProducts(category.Id, category.Name, products));
        }

        return result;
    }
}
