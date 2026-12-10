using System.Net;
using DevTools.Web.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DevTools.Web.Tests;

/// <summary>Loopback safety: other web pages and, on the desktop, anything without the launch cookie are refused.</summary>
public class LocalRequestGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Web_answers_same_origin_and_plain_requests()
    {
        await using var app = await StartAsync(token: null);
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, "/", origin: "http://localhost")).StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost:3000")] // another local dev server: same site, different origin
    [InlineData("null")]                 // sandboxed iframe or file:// page
    public async Task Requests_from_other_origins_are_refused(string origin)
    {
        await using var app = await StartAsync(token: null);

        var response = await SendAsync(app.GetTestClient(), "/", origin);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Desktop_refuses_requests_without_the_launch_cookie()
    {
        await using var app = await StartAsync(LaunchToken.Create());

        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetTestClient().GetAsync("/", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetTestClient().GetAsync("/_launch/wrong", Ct)).StatusCode);
    }

    [Fact]
    public async Task Desktop_window_gets_the_cookie_from_its_launch_url_then_gets_in()
    {
        var token = LaunchToken.Create();
        await using var app = await StartAsync(token);
        var client = app.GetTestClient();

        var launch = await client.GetAsync(LocalRequestGuard.LaunchPath(token), Ct);

        Assert.Equal(HttpStatusCode.Redirect, launch.StatusCode);
        Assert.Equal("/", launch.Headers.Location!.ToString());
        var cookie = Assert.Single(launch.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith($"{LocalRequestGuard.CookieName}={token.Value};", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        var home = await SendAsync(client, "/", origin: null, cookie: $"{LocalRequestGuard.CookieName}={token.Value}");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal("home", await home.Content.ReadAsStringAsync(Ct));

        var oldWindow = await SendAsync(client, "/", origin: null, cookie: $"{LocalRequestGuard.CookieName}={LaunchToken.Create().Value}");
        Assert.Equal(HttpStatusCode.Forbidden, oldWindow.StatusCode); // a cookie from an earlier launch
    }

    [Fact]
    public async Task Desktop_cookie_does_not_help_a_page_from_another_origin()
    {
        var token = LaunchToken.Create();
        await using var app = await StartAsync(token);

        var response = await SendAsync(app.GetTestClient(), "/", "https://evil.example", $"{LocalRequestGuard.CookieName}={token.Value}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void Tokens_are_long_random_and_url_safe()
    {
        var a = LaunchToken.Create();

        Assert.Equal(43, a.Value.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a.Value);
        Assert.NotEqual(a.Value, LaunchToken.Create().Value);
        Assert.True(a.Matches(a.Value));
        Assert.False(a.Matches(a.Value[..^1]));
        Assert.False(a.Matches(null));
    }

    // A minimal app with the guard in front of one endpoint, served in memory.
    private static async Task<WebApplication> StartAsync(LaunchToken? token)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (token is not null)
        {
            builder.Services.AddSingleton(token);
        }

        var app = builder.Build();
        app.UseLocalRequestGuard();
        app.MapGet("/", () => "home");
        await app.StartAsync(Ct);
        return app;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string path, string? origin, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return client.SendAsync(request, Ct);
    }
}
