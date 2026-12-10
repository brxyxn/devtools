namespace DevTools.Core.JsonMinifier;

/// <summary>Sample inputs from the approved design (the JSON Minifier frames in the Penpot design).</summary>
public static class MinifierSamples
{
    // Declared before Order: static fields initialise in text order, and Order is built from these.
    private static readonly string[] _skus = ["KB-104", "MS-220", "CB-USB-C", "HD-330", "MN-27Q", "DK-150", "WC-HD2", "SP-BT9"];

    private static readonly string[] _names =
    [
        "Mechanical keyboard, US layout, brown switches",
        "Wireless mouse, graphite, rechargeable",
        "USB-C to USB-C cable, braided, 2 m",
        "Over-ear headphones with noise cancelling",
        "27-inch monitor, QHD, height-adjustable stand",
        "Laptop dock, 12 ports, 100 W power delivery",
        "Webcam 1080p with privacy cover and stereo mic",
        "Bluetooth speaker, waterproof, 12 h battery",
    ];

    private static readonly string[] _categories = ["peripherals", "peripherals", "cables", "audio", "displays", "docks", "video", "audio"];
    private static readonly string[] _prices = ["89.0", "34.5", "12.99", "149.00", "319.0", "129.5", "59.90", "45.0"];
    private static readonly string[] _warehouses = ["MAD-1 Madrid Norte", "VLC-2 Valencia Puerto", "SVQ-1 Sevilla Sur"];

    /// <summary>Name the input editor shows for the sample.</summary>
    public const string OrderFileName = "order-ord_9f2c41.json";

    /// <summary>
    /// The mockup's order: 4-space indented, 418 lines, 12.4 KB, minifying to 7.1 KB (−42.7 %). It carries the values
    /// the fidelity promise is about: <c>89.0</c>, <c>1874.50</c>, <c>"Leave at reception\nRing twice"</c> and
    /// <c>"Ana Müller-Ruiz"</c>.
    /// </summary>
    public static string Order { get; } = BuildOrder();

    /// <summary>Name the input editor shows for <see cref="AppSettingsJsonc"/>.</summary>
    public const string AppSettingsFileName = "appsettings.Staging.json";

    /// <summary>The mockup's JSONC error case: 2 comments and 1 trailing comma; strict parsing fails at 3:5.</summary>
    public const string AppSettingsJsonc = """
        {
          "Logging": { "LogLevel": { "Default": "Information" } },
            // staging uses the shared replica
          "ConnectionStrings": {
            "Orders": "Host=db-staging;Database=orders;Pooling=true",
          },
          // TODO: remove after migration
          "FeatureFlags": { "NewCheckout": true }
        }
        """;

    // Written out by hand (not serialised) so numbers such as 149.00 keep their trailing zeros.
    private static string BuildOrder()
    {
        const int items = 32;
        var lines = new List<string>
        {
            "{",
            "    \"id\": \"ord_9f2c41\",",
            "    \"createdAt\": \"2026-12-01T09:14:22Z\",",
            "    \"customer\": {",
            "        \"id\": 48213,",
            "        \"name\": \"Ana Müller-Ruiz\",",
            "        \"email\": \"ana.ruiz@example.com\"",
            "    },",
            "    \"items\": [",
        };
        for (var k = 0; k < items; k++)
        {
            var fields = new List<string>
            {
                $"\"sku\": \"{_skus[k % 8]}\"",
                $"\"name\": \"{_names[k % 8]}\"",
                $"\"category\": \"{_categories[k % 8]}\"",
                $"\"qty\": {1 + (k % 3)}",
                $"\"price\": {_prices[k % 8]}",
                "\"currency\": \"EUR\"",
                "\"taxRate\": 0.21",
                $"\"giftWrap\": {(k % 5 == 0 ? "true" : "false")}",
                $"\"warehouse\": \"{_warehouses[k % 3]}\"",
                $"\"line\": {k + 1}",
            };
            if (k % 3 != 0)
            {
                fields.Add("\"discountCode\": \"WINTER10\"");
            }

            lines.Add("        {");
            for (var j = 0; j < fields.Count; j++)
            {
                lines.Add("            " + fields[j] + (j < fields.Count - 1 ? "," : ""));
            }

            lines.Add("        }" + (k < items - 1 ? "," : ""));
        }

        lines.AddRange(
        [
            "    ],",
            "    \"notes\": \"Leave at reception\\nRing twice\",",
            "    \"total\": 1874.50",
            "}",
        ]);

        return string.Join('\n', lines);
    }
}
