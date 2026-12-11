using System.Net.Http.Json;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

internal static class HttpClientExtensions
{
    /// <summary>The SPA's login sequence: fetch an antiforgery token, then post the credentials.</summary>
    public static async Task<HttpResponseMessage> LoginAsync(this HttpClient client, string email, string password)
    {
        var ct = TestContext.Current.CancellationToken;
        (await client.GetAsync("/api/auth/antiforgery", ct)).EnsureSuccessStatusCode();
        return await client.PostAsJsonAsync("/api/auth/login", new { email, password }, ct);
    }
}
