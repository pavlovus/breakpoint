using System.Net;
using System.Net.Http.Json;
using Slowshop.Api.Features.Products;
using Slowshop.Api.IntegrationTests.Infrastructure;

namespace Slowshop.Api.IntegrationTests;

public sealed class ProductsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_returns_a_page_of_20_products_ordered_by_id()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var products = await client.GetFromJsonAsync<List<ProductListItem>>("/api/products?page=2", Ct);

        Assert.NotNull(products);
        Assert.Equal(Enumerable.Range(21, 20), products.Select(p => p.Id));
    }

    [Fact]
    public async Task List_in_regression_mode_returns_exactly_the_same_data()
    {
        // The regression must only make the endpoint slower; functional tests stay green,
        // which is why a performance gate is needed to catch it (FR-10 AC5).
        await using var healthy = new SlowshopFactory(sql.ConnectionString);
        await using var regressed = new SlowshopFactory(sql.ConnectionString, regression: true);

        var expected = await healthy.CreateClient().GetStringAsync("/api/products?page=7", Ct);
        var actual = await regressed.CreateClient().GetStringAsync("/api/products?page=7", Ct);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public async Task List_rejects_page_out_of_range(int page)
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/products?page={page}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Search_finds_products_by_description_text()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        // Every seeded description ends with "Model <id>." — unique per product.
        var products = await client.GetFromJsonAsync<List<ProductListItem>>("/api/products/search?q=Model%201234.", Ct);

        Assert.NotNull(products);
        var product = Assert.Single(products);
        Assert.Equal(1234, product.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("this-search-term-is-way-too-long-for-the-endpoint-to-accept")]
    public async Task Search_rejects_missing_or_invalid_query(string q)
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/products/search?q={Uri.EscapeDataString(q)}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
