using System.Net;
using System.Net.Http.Json;
using Slowshop.Api.Features.Categories;
using Slowshop.Api.Features.Orders;
using Slowshop.Api.Features.Report;
using Slowshop.Api.IntegrationTests.Infrastructure;

namespace Slowshop.Api.IntegrationTests;

public sealed class CatalogAndOrdersTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Categories_with_products_returns_50_categories_with_5_products_each()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var categories = await client.GetFromJsonAsync<List<CategoryWithProducts>>("/api/categories/with-products", Ct);

        Assert.NotNull(categories);
        Assert.Equal(50, categories.Count);
        Assert.All(categories, c =>
        {
            Assert.Equal(5, c.TopProducts.Count);
            Assert.All(c.TopProducts, p => Assert.Equal(c.Id, p.CategoryId));
        });
    }

    [Fact]
    public async Task Create_order_stores_lines_and_returns_total()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();
        var page = await client.GetFromJsonAsync<List<Slowshop.Api.Features.Products.ProductListItem>>("/api/products?page=1", Ct);
        Assert.NotNull(page);
        var (first, second) = (page[0], page[1]);

        var response = await client.PostAsJsonAsync("/api/orders",
            new CreateOrderRequest([new CreateOrderLine(first.Id, 2), new CreateOrderLine(second.Id, 1)]), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreateOrderResponse>(Ct);
        Assert.NotNull(created);
        Assert.True(created.Id > 0);
        Assert.Equal((first.Price * 2) + second.Price, created.Total);
    }

    [Fact]
    public async Task Create_order_with_unknown_product_returns_400()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders",
            new CreateOrderRequest([new CreateOrderLine(999_999, 1)]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task Create_order_rejects_quantity_out_of_range(int quantity)
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders",
            new CreateOrderRequest([new CreateOrderLine(1, quantity)]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Report_counts_seeded_products()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var report = await client.GetFromJsonAsync<SalesReport>("/api/report", Ct);

        Assert.NotNull(report);
        Assert.Equal(10_000, report.Products);
    }
}
