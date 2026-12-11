using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Slowshop.Api.Data;
using Slowshop.Api.Infrastructure;

namespace Slowshop.Api.Features.Products;

public sealed record ProductListItem(int Id, string Name, decimal Price, int CategoryId);

[ApiController]
[Route("api/products")]
public sealed class ProductsController(ShopDbContext db, IOptions<DemoOptions> demo) : ControllerBase
{
    private const int PageSize = 20;

    /// <summary>
    /// Healthy baseline: paging on the clustered primary key + projection of four small columns.
    /// With <c>Demo:Regression</c> it does what a plausible "small refactoring" would do:
    /// loads whole entities (incl. the long Description) with their category, plus a COUNT(*) per request.
    /// The response is identical, only slower — exactly what the CI performance gate must catch.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProductListItem>>> List([FromQuery, Range(1, 500)] int page = 1, CancellationToken cancellationToken = default)
    {
        var skip = (page - 1) * PageSize;

        if (demo.Value.Regression)
        {
            var total = await db.Products.CountAsync(cancellationToken);
            Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var entities = await db.Products
                .Include(p => p.Category)
                .OrderBy(p => p.Id)
                .Skip(skip)
                .Take(PageSize)
                .ToListAsync(cancellationToken);
            return entities.Select(p => new ProductListItem(p.Id, p.Name, p.Price, p.CategoryId)).ToList();
        }

        return await db.Products
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .Skip(skip)
            .Take(PageSize)
            .Select(p => new ProductListItem(p.Id, p.Name, p.Price, p.CategoryId))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Slow by design: <c>LIKE '%q%'</c> on the unindexed Description column, sorted by an unindexed
    /// column → full scan + sort on every call; degrades with load as the database CPU saturates.
    /// Fix (documented in docs/slowshop-bottlenecks.md): full-text index or a search service.
    /// </summary>
    [HttpGet("search")]
    public async Task<ActionResult<IReadOnlyList<ProductListItem>>> Search(
        [FromQuery, Required, StringLength(50, MinimumLength = 2)] string q,
        CancellationToken cancellationToken = default) =>
        await db.Products
            .AsNoTracking()
            .Where(p => p.Description.Contains(q))
            .OrderBy(p => p.Name)
            .Take(PageSize)
            .Select(p => new ProductListItem(p.Id, p.Name, p.Price, p.CategoryId))
            .ToListAsync(cancellationToken);
}
