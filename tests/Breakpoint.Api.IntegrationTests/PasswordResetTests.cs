using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Email;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>A forgotten password (ADR-064): the link by email, the link from an administrator, and what it may do.</summary>
public sealed partial class PasswordResetTests(SqlServerFixture sql)
{
    private const string NewPassword = "Another-Horse-43";

    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:RegisterPermitsPerHour"] = "100",
        ["RateLimiting:LoginPermitsPerMinute"] = "100",
    };

    private static readonly Dictionary<string, string?> WithEmail = new(Limits)
    {
        ["Email:SmtpHost"] = "smtp.example",
        ["Email:From"] = "noreply@breakpoint.example",
        ["Email:PublicUrl"] = "https://breakpoint.example/",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Inbox : IEmailSender
    {
        private int _attempts;

        public ConcurrentQueue<(string To, string Body)> Messages { get; } = [];

        public bool Broken { get; set; }

        public int Attempts => Volatile.Read(ref _attempts);

        public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
        {
            if (!Broken)
            {
                Messages.Enqueue((to, body));
            }

            Interlocked.Increment(ref _attempts);
            return Broken ? throw new EmailException("down", new IOException()) : Task.CompletedTask;
        }

        /// <summary>The message leaves after the answer.</summary>
        public async Task WaitForAttemptsAsync(int count)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (Attempts < count)
            {
                await Task.Delay(10, timeout.Token);
            }
        }
    }

    private sealed class Site(ApiFactory factory, Inbox inbox, TestClock clock, HttpClient client) : IAsyncDisposable
    {
        public ApiFactory Factory => factory;

        public Inbox Inbox => inbox;

        public TestClock Clock => clock;

        public HttpClient Client => client;

        public Task<HttpResponseMessage> AskAsync(string email) => client.PostAsJsonAsync("/api/auth/password-reset", new { email }, Ct);

        public Task<HttpResponseMessage> CompleteAsync(string token, string password = NewPassword) =>
            client.PostAsJsonAsync("/api/auth/password-reset/complete", new { token, password }, Ct);

        public async Task<HttpStatusCode> LoginAsync(AppUser user, string password)
        {
            using var browser = factory.CreateBrowserClient();
            return (await browser.LoginAsync(user.Email!, password)).StatusCode;
        }

        public async Task<string> EmailedTokenAsync(AppUser user)
        {
            var before = inbox.Attempts;
            (await AskAsync(user.Email!)).EnsureSuccessStatusCode();
            await inbox.WaitForAttemptsAsync(before + 1);
            return LinkPattern().Match(inbox.Messages.Last().Body).Groups[1].Value;
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await factory.DisposeAsync();
        }
    }

    private async Task<Site> StartAsync(IReadOnlyDictionary<string, string?> settings)
    {
        var inbox = new Inbox();
        var clock = new TestClock();
        var factory = new ApiFactory(sql.ConnectionString, settings, s => s.AddSingleton<IEmailSender>(inbox).AddSingleton<TimeProvider>(clock));
        var client = factory.CreateBrowserClient();
        await client.GetAsync("/api/auth/antiforgery", Ct);
        return new Site(factory, inbox, clock, client);
    }

    private static async Task<string> LinkFromAdminAsync(HttpClient admin, Guid userId)
    {
        var response = await admin.PostAsync($"/api/admin/users/{userId}/password-reset-link", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LinkDto>(Ct))!.Token;
    }

    [Fact]
    public async Task The_emailed_link_sets_a_new_password_once_and_ends_the_old_sessions()
    {
        await using var site = await StartAsync(WithEmail);
        var (session, user) = await site.Factory.LoginAsNewUserAsync();
        using var _ = session;

        var token = await site.EmailedTokenAsync(user);
        var weak = await site.CompleteAsync(token, "short");
        var done = await site.CompleteAsync(token);
        var again = await site.CompleteAsync(token, "Third-Horse-44!");
        site.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(user.Email, site.Inbox.Messages.Single().To);
        Assert.Contains("https://breakpoint.example/reset-password#", site.Inbox.Messages.Single().Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("\"password\"", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.Client.GetAsync("/api/auth/me", Ct)).StatusCode); // no sign-in by link
        Assert.Equal(HttpStatusCode.Unauthorized, await site.LoginAsync(user, ApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, NewPassword));
    }

    [Fact]
    public async Task The_answer_does_not_say_whether_the_address_has_an_account_or_the_message_failed()
    {
        await using var site = await StartAsync(WithEmail);
        var user = await site.Factory.CreateUserAsync();

        var unknown = await site.AskAsync($"{Guid.NewGuid():N}@test.local");
        site.Inbox.Broken = true;
        var failed = await site.AskAsync(user.Email!);
        await site.Inbox.WaitForAttemptsAsync(1);
        site.Inbox.Broken = false;
        // The failed one does not count against the five minutes; it is given back just after the attempt.
        while (site.Inbox.Messages.IsEmpty)
        {
            (await site.AskAsync(user.Email!)).EnsureSuccessStatusCode();
            await Task.Delay(20, Ct);
        }

        var tooSoon = await site.AskAsync(user.Email!.ToUpperInvariant());
        await Task.Delay(200, Ct);

        Assert.All([unknown, failed, tooSoon], r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        Assert.Equal(await unknown.Content.ReadAsStringAsync(Ct), await failed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(user.Email, Assert.Single(site.Inbox.Messages).To);
    }

    [Fact]
    public async Task An_emailed_link_expires_after_an_hour_and_cannot_be_made_up()
    {
        await using var site = await StartAsync(WithEmail);
        var user = await site.Factory.CreateUserAsync();
        var token = await site.EmailedTokenAsync(user);

        var tampered = await site.CompleteAsync(token[..^4] + "AAAA");
        var garbage = await site.CompleteAsync("not a token");
        site.Clock.Advance(TimeSpan.FromMinutes(61));
        var late = await site.CompleteAsync(token);

        Assert.All([tampered, garbage, late], r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, ApiFactory.Password));
    }

    [Fact]
    public async Task Without_email_an_administrator_makes_the_link_which_lasts_a_day_and_is_audited()
    {
        await using var site = await StartAsync(Limits);
        var (admin, adminUser) = await site.Factory.LoginAsNewUserAsync(Roles.Admin);
        using var _ = admin;
        var user = await site.Factory.CreateUserAsync();

        Assert.Equal("""{"byEmail":false}""", await site.Client.GetStringAsync("/api/auth/password-reset", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await site.AskAsync(user.Email!)).StatusCode);

        var token = await LinkFromAdminAsync(admin, user.Id);
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, ApiFactory.Password)); // nothing changes until it is used
        site.Clock.Advance(TimeSpan.FromHours(23));
        var done = await site.CompleteAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, NewPassword));
        await using var scope = site.Factory.Services.CreateAsyncScope();
        var audit = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries
            .Where(a => a.EntityId == user.Id.ToString()).OrderBy(a => a.At).Select(a => new { a.Action, a.UserId }).ToListAsync(Ct);
        Assert.Equal([("user.password-reset-link", adminUser.Id), ("user.password-reset", user.Id)], audit.Select(a => (a.Action, (Guid)a.UserId!)));
    }

    [Fact]
    public async Task Only_an_administrator_can_make_a_link()
    {
        await using var site = await StartAsync(Limits);
        var (client, user) = await site.Factory.LoginAsNewUserAsync();
        using var _ = client;
        var (admin, _) = await site.Factory.LoginAsNewUserAsync(Roles.Admin);
        using var __ = admin;

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/admin/users/{user.Id}/password-reset-link", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.Client.PostAsync($"/api/admin/users/{user.Id}/password-reset-link", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/users/{Guid.NewGuid()}/password-reset-link", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_reset_unlocks_after_wrong_passwords_but_never_enables_a_disabled_account()
    {
        await using var site = await StartAsync(WithEmail);
        var (admin, _) = await site.Factory.LoginAsNewUserAsync(Roles.Admin);
        using var __ = admin;
        var user = await site.Factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
        {
            await site.LoginAsync(user, "wrong");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await site.LoginAsync(user, ApiFactory.Password));
        Assert.Equal(HttpStatusCode.NoContent, (await site.CompleteAsync(await LinkFromAdminAsync(admin, user.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, NewPassword));

        var token = await LinkFromAdminAsync(admin, user.Id);
        (await admin.PostAsync($"/api/admin/users/{user.Id}/disable", null, Ct)).EnsureSuccessStatusCode();
        var whileDisabled = await site.CompleteAsync(token, "Third-Horse-44!");
        var newLink = await admin.PostAsync($"/api/admin/users/{user.Id}/password-reset-link", null, Ct);
        var asked = await site.AskAsync(user.Email!);
        (await admin.PostAsync($"/api/admin/users/{user.Id}/enable", null, Ct)).EnsureSuccessStatusCode();
        var afterEnable = await site.CompleteAsync(token, "Third-Horse-44!");

        Assert.Equal(HttpStatusCode.BadRequest, whileDisabled.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, newLink.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        Assert.Empty(site.Inbox.Messages);
        Assert.Equal(HttpStatusCode.BadRequest, afterEnable.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, NewPassword));
    }

    [Fact]
    public async Task The_same_link_twice_at_once_sets_one_password()
    {
        await using var site = await StartAsync(Limits);
        var (admin, _) = await site.Factory.LoginAsNewUserAsync(Roles.Admin);
        using var __ = admin;
        var user = await site.Factory.CreateUserAsync();
        var token = await LinkFromAdminAsync(admin, user.Id);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => site.CompleteAsync(token, $"Parallel-Horse-{i}")));

        var winner = Assert.Single(Enumerable.Range(0, 6), i => answers[i].StatusCode == HttpStatusCode.NoContent);
        Assert.All(answers.Where((_, i) => i != winner), r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal(HttpStatusCode.OK, await site.LoginAsync(user, $"Parallel-Horse-{winner}"));
    }

    [GeneratedRegex("/reset-password#(\\S+)")]
    private static partial Regex LinkPattern();

    private sealed record LinkDto(string Token);
}
