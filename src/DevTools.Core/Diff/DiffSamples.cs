namespace DevTools.Core.Diff;

/// <summary>The mockup's comparison: an appsettings file and its staging variant (3 changes, +4 −1 ~4).</summary>
public static class DiffSamples
{
    public const string LeftName = "appsettings.json";
    public const string RightName = "appsettings.Staging.json";

    // The 18 lines both files share after the Checkout section.
    private const string Shared = """
          "FeatureFlags": {
            "NewSearch": true,
            "BulkExport": false,
            "DarkLaunch": false
          },
          "Cors": {
            "AllowedOrigins": [
              "https://shop.example.com",
              "https://admin.example.com"
            ]
          },
          "Kestrel": {
            "Endpoints": {
              "Http": {
                "Url": "http://localhost:5000"
              }
            }
          },
          "AllowedHosts": "*"
        }

        """;

    // DEV NOTE: raw string literals keep the source file's line endings (CRLF in a Windows checkout with
    // core.autocrlf), so every sample ends with ReplaceLineEndings("\n") to be the same bytes on every OS.
    public static string Left { get; } = ("""
        {
          "Logging": {
            "LogLevel": {
              "Default": "Information",
              "Microsoft.AspNetCore": "Warning"
            }
          },
          "ConnectionStrings": {
            "Orders": "Data Source=orders.db"
          },
          "Checkout": {
            "Provider": "stripe",
            "UseLegacyTax": true,
            "TimeoutSeconds": 30,
            "Retries": 3
          },

        """ + Shared).ReplaceLineEndings("\n");

    public static string Right { get; } = ("""
        {
          "Logging": {
            "LogLevel": {
              "Default": "Warning",
              "Microsoft.AspNetCore": "Warning"
            }
          },
          "ConnectionStrings": {
            "Orders": "Server=sql-staging.internal;Database=orders"
          },
          "Checkout": {
            "Provider": "stripe",
            "TimeoutSeconds": 45,
            "Retries": 3,
            "CircuitBreaker": {
              "FailureThreshold": 5,
              "BreakSeconds": 30
            }
          },

        """ + Shared).ReplaceLineEndings("\n");
}
