namespace DevTools.Core.JsonNormalizer;

/// <summary>Sample input from the approved design (the JSON Normalizer frames in the Penpot design).</summary>
public static class NormalizerSamples
{
    /// <summary>Name the input editor shows for the sample.</summary>
    public const string UsersExportFileName = "users-export.json";

    /// <summary>
    /// The mockup's <c>users-export.json</c>: the first user and the surrounding keys exactly as the mockup shows them,
    /// plus the three users it folds away. In snake_case it has 38 keys to rename, 17 already snake_case and one
    /// collision (<c>user_id</c> + <c>userId</c> at <c>$.Users[0].profile</c>, <c>user_id_2</c> on output line 10).
    /// </summary>
    // ReplaceLineEndings: a Windows checkout (core.autocrlf) gives this file CRLF line ends, and the sample must be
    // the same text on every machine.
    public static string UsersExport { get; } = """
        {
          "requestID": "req_01JE6Y",
          "HTTPSRedirect": true,
          "Users": [
            {
              "userID": 48213,
              "displayName": "Ana Ruiz",
              "profile": {
                "user_id": "u-48213",
                "userId": "legacy-0091",
                "avatarURL": "https://cdn.example.com/a/48213.png",
                "lastLoginAt": "2026-12-01T09:14:22Z"
              },
              "emailNotifications": { "OrderShipped": true, "weeklyDigest": false },
              "IPAllowList": ["10.0.0.0/8"]
            },
            {
              "userID": 48214,
              "displayName": "Bruno Costa",
              "role": "admin",
              "locale": "pt-BR",
              "phoneNumber": "+55 11 5555 0142",
              "profile": {
                "avatarURL": "https://cdn.example.com/a/48214.png",
                "lastLoginAt": "2026-11-30T18:02:51Z"
              },
              "emailNotifications": { "OrderShipped": false, "weeklyDigest": true },
              "IPAllowList": []
            },
            {
              "userID": 48215,
              "displayName": "Chen Wei",
              "role": "editor",
              "locale": "zh-CN",
              "team": "growth",
              "lastLoginIP": "192.0.2.44",
              "profile": {
                "avatarURL": "https://cdn.example.com/a/48215.png",
                "lastLoginAt": "2026-11-29T07:45:10Z"
              },
              "emailNotifications": { "OrderShipped": true, "weeklyDigest": true },
              "IPAllowList": ["192.0.2.0/24"]
            },
            {
              "userID": 48216,
              "displayName": "Dana Müller",
              "role": "viewer",
              "locale": "de-DE",
              "team": "support",
              "status": "invited",
              "score": 89.0,
              "profile": {
                "avatarURL": "https://cdn.example.com/a/48216.png",
                "lastLoginAt": "2026-11-02T12:00:00Z"
              },
              "emailNotifications": { "OrderShipped": false, "weeklyDigest": false },
              "IPAllowList": ["10.0.0.0/8", "172.16.0.0/12"]
            }
          ],
          "metadata": { "note": "camelCase values stay camelCase" }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>The mockup's error state: a trailing comma after <c>lastLoginAt</c> on line 12; parsing fails at 13:7.</summary>
    public static string UsersExportBroken { get; } =
        UsersExport.Replace("\"lastLoginAt\": \"2026-12-01T09:14:22Z\"", "\"lastLoginAt\": \"2026-12-01T09:14:22Z\",", StringComparison.Ordinal);
}
