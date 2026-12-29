using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;

namespace Breakpoint.Api.Infrastructure;

/// <summary>Adds append-only audit entries (§17); saved together with the change they describe.</summary>
public static class AuditLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // People read these entries, and an enum's number could change its meaning later.
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Add(
        AppDbContext db, DateTimeOffset at, Guid? userId, string action, string entityType, Guid entityId, object details)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.AuditEntries.Add(new AuditEntry
        {
            At = at,
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId.ToString(),
            Details = JsonSerializer.Serialize(details, Json),
        });
    }
}
