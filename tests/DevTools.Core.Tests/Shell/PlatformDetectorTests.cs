using DevTools.Core.Shell;

namespace DevTools.Core.Tests.Shell;

public class PlatformDetectorTests
{
    private const string MacSafari = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";
    private const string WindowsChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string LinuxFirefox = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

    [Theory]
    [InlineData("\"macOS\"", WindowsChrome, false, KeyPlatform.Mac)]      // the client hint wins over the user agent
    [InlineData("\"Windows\"", null, true, KeyPlatform.Windows)]
    [InlineData(null, MacSafari, false, KeyPlatform.Mac)]                 // Safari sends no client hints
    [InlineData(null, LinuxFirefox, true, KeyPlatform.Windows)]           // Linux uses Windows labels; host OS ignored
    [InlineData(null, "Photino WebView", true, KeyPlatform.Mac)]          // desktop window: fall back to the host OS
    [InlineData(null, "Photino WebView", false, KeyPlatform.Windows)]
    [InlineData("", null, false, KeyPlatform.Windows)]
    public void Detect(string? hint, string? userAgent, bool hostIsMac, KeyPlatform expected)
    {
        Assert.Equal(expected, PlatformDetector.Detect(hint, userAgent, hostIsMac));
    }
}
