namespace Breakpoint.Api.Features.Auth;

public sealed record MeResponse(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles);
