namespace DevTools.Core.Shell;

/// <summary>
/// Decides whether to show Windows/Linux or macOS key labels for a request.
/// In a normal browser the request headers say which OS the <em>user</em> is on (in Docker the server OS says
/// nothing about that). Photino's webview reports only "Photino WebView" by default (spike 1); the desktop app
/// now sets a user agent that names the OS, and if one ever does not, browser and server are the same machine
/// there, so the host OS is the answer.
/// </summary>
public static class PlatformDetector
{
    /// <param name="clientHintPlatform">The <c>Sec-CH-UA-Platform</c> header (Chromium browsers), e.g. <c>"macOS"</c> with quotes.</param>
    /// <param name="userAgent">The <c>User-Agent</c> header.</param>
    /// <param name="hostIsMac">Fallback when neither header names an OS: is this process running on macOS?</param>
    public static KeyPlatform Detect(string? clientHintPlatform, string? userAgent, bool hostIsMac)
    {
        var hint = clientHintPlatform?.Trim('"', ' ');
        if (!string.IsNullOrEmpty(hint))
        {
            return IsMacName(hint) ? KeyPlatform.Mac : KeyPlatform.Windows;
        }

        if (!string.IsNullOrEmpty(userAgent))
        {
            if (IsMacName(userAgent))
            {
                return KeyPlatform.Mac;
            }

            if (userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase)
                || userAgent.Contains("Linux", StringComparison.OrdinalIgnoreCase)
                || userAgent.Contains("X11", StringComparison.OrdinalIgnoreCase))
            {
                return KeyPlatform.Windows;
            }
        }

        return hostIsMac ? KeyPlatform.Mac : KeyPlatform.Windows;
    }

    private static bool IsMacName(string s) =>
        s.Contains("Mac", StringComparison.OrdinalIgnoreCase)
        || s.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
        || s.Contains("iPad", StringComparison.OrdinalIgnoreCase)
        || s.Contains("iOS", StringComparison.Ordinal);
}
