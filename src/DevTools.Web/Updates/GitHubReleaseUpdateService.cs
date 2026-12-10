using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using DevTools.Core.Settings;
using DevTools.Core.Shell;
using DevTools.Core.Updates;

namespace DevTools.Web.Updates;

/// <summary>
/// Web and Docker updates: asks the GitHub Releases API for the latest release and reports it. Installing is up to
/// the user (pull the image or the source); only the desktop app replaces itself.
/// </summary>
public sealed class GitHubReleaseUpdateService(
    IHttpClientFactory httpFactory,
    AppInfo app,
    ISettingsStore settings,
    ISecretStore secrets,
    TimeProvider clock) : UpdateService(settings, secrets, clock)
{
    /// <summary>Name of the HttpClient registered for this service.</summary>
    public const string HttpClientName = "github-releases";

    // https://github.com/owner/repo → https://api.github.com/repos/owner/repo/releases/latest (drafts and
    // pre-releases are never "latest").
    private static readonly Uri _latestReleaseUri =
        new($"https://api.github.com/repos/{new Uri(ReleaseFeed.RepositoryUrl).AbsolutePath.Trim('/')}/releases/latest");

    public override bool CanRestartToUpdate => false;

    protected override async Task<string?> FindNewerAsync(CancellationToken ct)
    {
        // DEV NOTE: IHttpClientFactory hands out HttpClients that share pooled connections (creating `new
        // HttpClient()` per call can exhaust sockets). Go's http.Client is safe to share by default; .NET needed this.
        var http = httpFactory.CreateClient(HttpClientName);

        using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseUri);
        // GitHub rejects API requests without a User-Agent.
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("DevTools", app.Version));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await http.SendAsync(request, ct);
        switch (response.StatusCode)
        {
            // "latest" answers 404 while the repository has no published release.
            case HttpStatusCode.NotFound:
                throw new InvalidOperationException("No release found on GitHub.");
            case HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests:
                throw new InvalidOperationException("GitHub refused the request (rate limit). Try again later.");
        }

        response.EnsureSuccessStatusCode();
        // DEV NOTE: ReadFromJsonAsync deserialises the body straight into a type (Go: json.NewDecoder(body).Decode).
        var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(ct)
            ?? throw new InvalidOperationException("GitHub returned an empty release.");

        return ReleaseVersion.TryParse(release.TagName, out var latest) && ReleaseVersion.IsNewer(release.TagName, app.Version)
            ? latest.ToString()
            : null;
    }

    // Only the field we need from https://docs.github.com/rest/releases/releases#get-the-latest-release.
    // DEV NOTE: [property: JsonPropertyName] puts the attribute on the generated property, mapping JSON "tag_name"
    // to TagName — Go's `json:"tag_name"` struct tag.
    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string TagName);
}
