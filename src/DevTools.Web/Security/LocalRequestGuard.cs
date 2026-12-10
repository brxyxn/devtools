using System.Security.Cryptography;
using System.Text;

namespace DevTools.Web.Security;

/// <summary>
/// The desktop window's secret for this run. Only the window knows it (it is in the first URL the window loads), so
/// other programs and web pages that find the port cannot use the app. A new one is made at every launch.
/// </summary>
public sealed class LaunchToken
{
    private readonly byte[] _bytes;

    private LaunchToken(string value)
    {
        Value = value;
        _bytes = Encoding.ASCII.GetBytes(value);
    }

    /// <summary>URL-safe text, 43 characters (256 random bits).</summary>
    public string Value { get; }

    // DEV NOTE: RandomNumberGenerator is the cryptographic RNG (Go: crypto/rand), not System.Random (math/rand).
    public static LaunchToken Create() =>
        new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    /// <summary>Compares in constant time, so the response time does not reveal how many leading characters matched.</summary>
    // DEV NOTE: CryptographicOperations.FixedTimeEquals is Go's subtle.ConstantTimeCompare.
    public bool Matches(string? candidate) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(_bytes, Encoding.ASCII.GetBytes(candidate));
}

/// <summary>
/// Loopback safety (ARCHITECTURE.md → Loopback safety). Any web page open in the user's browser can send requests to
/// <c>http://localhost:&lt;port&gt;</c>; CORS does not stop it sending them, and it does not apply to WebSockets at
/// all, so a page could open the Blazor connection and drive the app. Two checks, before anything else runs:
/// <list type="number">
/// <item>Every channel: a request that says it comes from another origin (the browser's <c>Origin</c> header) is
/// refused. Browsers always send it for WebSockets and for cross-origin POSTs, and a page cannot fake it.</item>
/// <item>Desktop only (a <see cref="LaunchToken"/> is registered): every request needs the launch cookie. The window
/// gets it from <c>/_launch/&lt;token&gt;</c>, its first URL; the cookie is SameSite=Strict and HttpOnly.</item>
/// </list>
/// Host header validation (DNS rebinding) is ASP.NET Core's host filtering, configured by <c>AllowedHosts</c>.
/// </summary>
public static class LocalRequestGuard
{
    public const string LaunchPathPrefix = "/_launch/";
    public const string CookieName = "devtools_launch";

    /// <summary>The URL the desktop window opens first: it sets the cookie and redirects to Home.</summary>
    public static string LaunchPath(LaunchToken token) => LaunchPathPrefix + token.Value;

    // DEV NOTE: app.Use(async (context, next) => …) is inline middleware — the same shape as an Express
    // `(req, res, next)` handler or a Go `func(next http.Handler) http.Handler` wrapper: do checks, then either answer
    // the request yourself or call next() to pass it down the pipeline.
    public static IApplicationBuilder UseLocalRequestGuard(this IApplicationBuilder app)
    {
        var token = app.ApplicationServices.GetService<LaunchToken>();

        return app.Use(async (context, next) =>
        {
            var request = context.Request;

            if (!IsSameOrigin(request))
            {
                await RefuseAsync(context);
                return;
            }

            if (token is not null)
            {
                if (request.Path.StartsWithSegments(LaunchPathPrefix.TrimEnd('/'), out var rest))
                {
                    if (!token.Matches(rest.Value?.TrimStart('/')))
                    {
                        await RefuseAsync(context);
                        return;
                    }

                    context.Response.Cookies.Append(CookieName, token.Value, new CookieOptions
                    {
                        HttpOnly = true,                   // page scripts cannot read it
                        SameSite = SameSiteMode.Strict,    // never sent with requests started by another site
                        Path = "/",
                        IsEssential = true,
                        // No Secure flag: the window talks plain http to localhost. No expiry: it dies with the window.
                    });
                    context.Response.Redirect("/");
                    return;
                }

                if (!token.Matches(request.Cookies[CookieName]))
                {
                    await RefuseAsync(context);
                    return;
                }
            }

            await next(context);
        });
    }

    // No Origin header: a same-origin GET, or a request not made by a browser page. Otherwise it must name this
    // host exactly; "null" (sandboxed iframes, file:// pages) is refused too.
    private static bool IsSameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        return origin.Length == 0
            || string.Equals(origin, $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);
    }

    private static Task RefuseAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsync("DevTools only answers its own window. Open it from the DevTools app.");
    }
}
