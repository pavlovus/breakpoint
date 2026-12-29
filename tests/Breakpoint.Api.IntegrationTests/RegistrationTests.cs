using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Breakpoint.Api.Features.Registration;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>Open registration (F-22, ADR-054).</summary>
public sealed partial class RegistrationTests(SqlServerFixture sql)
{
    private static readonly Dictionary<string, string?> Open = new()
    {
        ["Registration:Enabled"] = "true",
        ["Registration:PublicUrl"] = "https://breakpoint.example/",
        ["Registration:MaxUsers"] = "100000",
        ["Email:SmtpHost"] = "smtp.example",
        ["Email:From"] = "noreply@breakpoint.example",
        ["RateLimiting:RegisterPermitsPerHour"] = "100",
        ["RateLimiting:LoginPermitsPerMinute"] = "100",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Inbox : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Messages { get; } = [];

        public bool Broken { get; set; }

        public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
        {
            if (Broken)
            {
                throw new EmailException("down", new IOException());
            }

            Messages.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    private sealed class Site(ApiFactory factory, Inbox inbox, TestClock clock, HttpClient client) : IAsyncDisposable
    {
        public ApiFactory Factory => factory;

        public Inbox Inbox => inbox;

        public TestClock Clock => clock;

        public HttpClient Client => client;

        public Task<HttpResponseMessage> AskAsync(string email) => client.PostAsJsonAsync("/api/auth/register", new { email }, Ct);

        public Task<HttpResponseMessage> CompleteAsync(string token, string password = ApiFactory.Password) =>
            client.PostAsJsonAsync("/api/auth/register/complete", new { token, displayName = "New User", password }, Ct);

        public string LastToken() => LinkPattern().Match(inbox.Messages[^1].Body).Groups[1].Value;

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await factory.DisposeAsync();
        }
    }

    private async Task<Site> StartAsync(params (string Key, string Value)[] settings)
    {
        var all = new Dictionary<string, string?>(Open);
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        var inbox = new Inbox();
        var clock = new TestClock();
        var factory = new ApiFactory(sql.ConnectionString, all, s => s.AddSingleton<IEmailSender>(inbox).AddSingleton<TimeProvider>(clock));
        var client = factory.CreateBrowserClient();
        await client.GetAsync("/api/auth/antiforgery", Ct);
        return new Site(factory, inbox, clock, client);
    }

    private static string NewEmail() => $"{Guid.NewGuid():N}@test.local";

    [Fact]
    public async Task Registration_is_closed_by_default()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateBrowserClient();
        await client.GetAsync("/api/auth/antiforgery", Ct);

        Assert.Equal("""{"enabled":false}""", await client.GetStringAsync("/api/auth/register", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/auth/register", new { email = NewEmail() }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/auth/register/complete", new { token = "x", displayName = "X", password = ApiFactory.Password }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_link_in_the_message_creates_an_ordinary_account_and_signs_in()
    {
        await using var site = await StartAsync();
        var email = NewEmail();

        var asked = await site.AskAsync(email);
        var loginBefore = await site.Client.PostAsJsonAsync("/api/auth/login", new { email, password = ApiFactory.Password }, Ct);
        var completed = await site.CompleteAsync(site.LastToken());
        var me = await site.Client.GetFromJsonAsync<MeDto>("/api/auth/me", Ct);
        var project = await site.Client.PostAsJsonAsync("/api/projects", new { name = "First" }, Ct); // the new antiforgery token works
        var admin = await site.Client.GetAsync("/api/admin/users", Ct);

        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        Assert.Equal(email, site.Inbox.Messages.Single().To);
        Assert.Contains("https://breakpoint.example/register#", site.Inbox.Messages[0].Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, loginBefore.StatusCode);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal((email, "User"), (me!.Email, Assert.Single(me.Roles)));
        Assert.Equal(HttpStatusCode.Created, project.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
    }

    [Fact]
    public async Task A_link_works_once_and_only_for_a_day_and_cannot_be_made_up()
    {
        await using var site = await StartAsync();
        await site.AskAsync(NewEmail());
        var token = site.LastToken();

        var weak = await site.CompleteAsync(token, "short");
        var tampered = await site.CompleteAsync(token[..^4] + "AAAA");
        var garbage = await site.CompleteAsync("not a token");
        var first = await site.CompleteAsync(token);
        using var other = site.Factory.CreateBrowserClient();
        await other.GetAsync("/api/auth/antiforgery", Ct);
        var second = await other.PostAsJsonAsync("/api/auth/register/complete", new { token, displayName = "X", password = "Another-Horse-42" }, Ct);
        await other.PostAsJsonAsync("/api/auth/register", new { email = NewEmail() }, Ct);
        var late = site.LastToken();
        site.Clock.Advance(TimeSpan.FromHours(25));
        var expired = await other.PostAsJsonAsync("/api/auth/register/complete", new { token = late, displayName = "X", password = ApiFactory.Password }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("\"password\"", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
    }

    [Fact]
    public async Task An_address_with_an_account_gets_the_same_answer_and_a_different_message()
    {
        await using var site = await StartAsync();
        var known = (await site.Factory.CreateUserAsync()).Email!;

        var forKnown = await site.AskAsync(known);
        var forNew = await site.AskAsync(NewEmail());

        Assert.Equal((forNew.StatusCode, await forNew.Content.ReadAsStringAsync(Ct)), (forKnown.StatusCode, await forKnown.Content.ReadAsStringAsync(Ct)));
        Assert.Contains("already has one", site.Inbox.Messages[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("register#", site.Inbox.Messages[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_address_gets_one_message_in_five_minutes_and_the_site_a_limited_number_a_day()
    {
        await using var site = await StartAsync(("Registration:MaxEmailsPerDay", "2"));
        var email = NewEmail();

        await site.AskAsync(email);
        var tooSoon = await site.AskAsync(email.ToUpperInvariant());
        var afterTwo = site.Inbox.Messages.Count;
        site.Clock.Advance(TimeSpan.FromMinutes(6));
        await site.AskAsync(email);
        var overLimit = await site.AskAsync(NewEmail());
        site.Clock.Advance(TimeSpan.FromDays(1));
        var nextDay = await site.AskAsync(NewEmail());

        Assert.Equal(HttpStatusCode.Accepted, tooSoon.StatusCode);
        Assert.Equal(1, afterTwo);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, overLimit.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, nextDay.StatusCode);
        Assert.Equal(3, site.Inbox.Messages.Count);
    }

    [Fact]
    public async Task A_failed_message_is_reported_and_can_be_asked_for_again_at_once()
    {
        await using var site = await StartAsync();
        var email = NewEmail();
        site.Inbox.Broken = true;

        var failed = await site.AskAsync(email);
        site.Inbox.Broken = false;
        await site.AskAsync(email);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Single(site.Inbox.Messages);
    }

    [Theory]
    [InlineData("someone <victim@example.com>")]
    [InlineData("a@b@c")]
    [InlineData("two words@example.com")]
    [InlineData("a@example.com\r\nBcc: b@example.com")]
    public async Task Only_a_plain_address_gets_a_message(string email)
    {
        await using var site = await StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await site.AskAsync(email)).StatusCode);
        Assert.Empty(site.Inbox.Messages);
    }

    [Fact]
    public async Task A_full_site_takes_no_registrations_and_the_form_is_limited_per_client()
    {
        await using var full = await StartAsync(("Registration:MaxUsers", "0"));
        await using var limited = await StartAsync(("RateLimiting:RegisterPermitsPerHour", "1"));

        var refused = await full.AskAsync(NewEmail());
        await limited.AskAsync(NewEmail());
        var tooMany = await limited.AskAsync(NewEmail());

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Empty(full.Inbox.Messages);
        Assert.Equal(HttpStatusCode.TooManyRequests, tooMany.StatusCode);
    }

    [Theory]
    [InlineData("Registration:PublicUrl", "")]
    [InlineData("Email:SmtpHost", "")]
    [InlineData("Email:From", "not an address")]
    public async Task The_api_refuses_to_start_half_configured(string key, string value)
    {
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>(Open) { [key] = value });

        Assert.Contains("Registration:Enabled needs", Assert.ThrowsAny<InvalidOperationException>(() => factory.Services).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_message_goes_out_over_smtp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = ReceiveMailAsync(listener);
        var sender = new SmtpEmailSender(new EmailOptions
        {
            SmtpHost = "127.0.0.1", SmtpPort = ((IPEndPoint)listener.LocalEndpoint).Port, From = "noreply@breakpoint.example", UseTls = false,
        });

        await sender.SendAsync("new@example.com", "Hello", "The link", Ct);

        var mail = await received;
        Assert.Contains("RCPT TO:<new@example.com>", mail, StringComparison.Ordinal);
        Assert.Contains("Subject: Hello", mail, StringComparison.Ordinal);
        Assert.Contains("The link", mail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_smtp_server_is_an_email_error()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var sender = new SmtpEmailSender(new EmailOptions { SmtpHost = "127.0.0.1", SmtpPort = port, From = "a@b.example", UseTls = false });

        var error = await Assert.ThrowsAsync<EmailException>(() => sender.SendAsync("new@example.com", "s", "b", Ct));

        Assert.DoesNotContain("new@example.com", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Just enough of an SMTP server for one message; returns everything the client said.</summary>
    private static async Task<string> ReceiveMailAsync(TcpListener listener)
    {
        using var connection = await listener.AcceptTcpClientAsync(Ct);
        using var reader = new StreamReader(connection.GetStream(), Encoding.ASCII);
        await using var writer = new StreamWriter(connection.GetStream(), Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        var said = new StringBuilder();
        var inData = false;
        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync(Ct) is { } line)
        {
            said.AppendLine(line);
            if (inData && line != ".")
            {
                continue;
            }

            if (line == "QUIT")
            {
                await writer.WriteLineAsync("221 bye");
                break;
            }

            inData = line == "DATA";
            await writer.WriteLineAsync(inData ? "354 go on" : "250 ok");
            if (line == ".")
            {
                break;
            }
        }

        return said.ToString();
    }

    [GeneratedRegex("/register#(\\S+)")]
    private static partial Regex LinkPattern();

    private sealed record MeDto(string Email, string[] Roles);
}
