using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slowshop.Api.Data;

namespace Slowshop.Api.Features.Report;

public sealed record SalesReport(int Products, int Orders, decimal Revenue);

[ApiController]
[Route("api/report")]
public sealed class ReportController(ShopDbContext db) : ControllerBase
{
    /// <summary>
    /// Deliberate sync-over-async: <c>.Result</c> blocks a thread-pool thread for every database call.
    /// Fine with a few users; under load the pool runs out of threads, new requests queue up and latency
    /// grows non-linearly (thread-pool starvation) while CPU stays low. Fix: <c>await</c> all the way.
    /// </summary>
    [HttpGet]
    public ActionResult<SalesReport> Get()
    {
        var products = db.Products.CountAsync().Result;
        var orders = db.Orders.CountAsync().Result;
        var revenue = db.Orders.SumAsync(o => (decimal?)o.Total).Result ?? 0m;
        return new SalesReport(products, orders, revenue);
    }
}
