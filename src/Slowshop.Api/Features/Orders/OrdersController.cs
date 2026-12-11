using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slowshop.Api.Data;
using Slowshop.Api.Data.Entities;

namespace Slowshop.Api.Features.Orders;

public sealed record CreateOrderLine([Range(1, int.MaxValue)] int ProductId, [Range(1, 10)] int Quantity);

public sealed record CreateOrderRequest([Required, MinLength(1), MaxLength(10)] IReadOnlyList<CreateOrderLine> Lines);

public sealed record CreateOrderResponse(int Id, decimal Total);

[ApiController]
[Route("api/orders")]
public sealed class OrdersController(ShopDbContext db, TimeProvider clock) : ControllerBase
{
    /// <summary>A realistic write: read prices, insert the order and its lines in one transaction (SaveChanges).</summary>
    [HttpPost]
    [ProducesResponseType<CreateOrderResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateOrderResponse>> Create(CreateOrderRequest request, CancellationToken cancellationToken)
    {
        var productIds = request.Lines.Select(l => l.ProductId).Distinct().ToList();
        var prices = await db.Products
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Price, cancellationToken);

        var unknown = productIds.Where(id => !prices.ContainsKey(id)).ToList();
        if (unknown.Count > 0)
        {
            ModelState.AddModelError(nameof(request.Lines), $"Unknown product id(s): {string.Join(", ", unknown)}.");
            return ValidationProblem(ModelState);
        }

        var order = new Order
        {
            CreatedAt = clock.GetUtcNow(),
            Lines = [.. request.Lines.Select(l => new OrderLine { ProductId = l.ProductId, Quantity = l.Quantity, UnitPrice = prices[l.ProductId] })],
        };
        order.Total = order.Lines.Sum(l => l.UnitPrice * l.Quantity);

        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        return StatusCode(StatusCodes.Status201Created, new CreateOrderResponse(order.Id, order.Total));
    }
}
