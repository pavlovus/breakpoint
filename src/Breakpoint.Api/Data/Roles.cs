namespace Breakpoint.Api.Data;

/// <summary>The two roles of Phase A (§2.1). Seeded by the migration with fixed ids.</summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";

    public static readonly Guid AdminId = new("0193b5a0-0000-7000-8000-000000000001");
    public static readonly Guid UserId = new("0193b5a0-0000-7000-8000-000000000002");
}
