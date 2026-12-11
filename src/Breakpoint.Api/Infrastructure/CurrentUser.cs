using System.Security.Claims;

namespace Breakpoint.Api.Infrastructure;

/// <summary>The caller whose data a <see cref="Data.AppDbContext"/> may see (owner query filter).</summary>
public interface ICurrentUser
{
    /// <summary>Null for anonymous callers and background work: the owner filter then matches nothing.</summary>
    Guid? Id { get; }
}

internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid? Id =>
        Guid.TryParse(accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}

/// <summary>For design-time tools and test setup, which run outside any request.</summary>
public sealed class NoCurrentUser : ICurrentUser
{
    public static readonly NoCurrentUser Instance = new();

    public Guid? Id => null;
}
