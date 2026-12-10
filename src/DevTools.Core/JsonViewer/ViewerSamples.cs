using System.Globalization;
using System.Text;

namespace DevTools.Core.JsonViewer;

/// <summary>"Load sample": an API response with 248 orders (≈ 180 KB), the mockup's first order included.</summary>
public static class ViewerSamples
{
    public const string FileName = "orders-response.json";

    public const int OrderCount = 248;

    private static readonly Lazy<string> _orders = new(BuildOrders);

    /// <summary>The sample text: two-space indent, LF line endings, the same on every machine.</summary>
    public static string Orders => _orders.Value;

    private static readonly string[] _first = ["ana", "luis", "marta", "jon", "ines", "pablo", "sara", "diego", "lucia", "omar", "carla", "ivan"];
    private static readonly string[] _last = ["ruiz", "garcia", "lopez", "martin", "sanz", "navarro", "torres", "vidal", "moreno", "gil"];
    private static readonly (string Sku, string Price)[] _products =
    [
        ("KB-104", "89.0"), ("MS-220", "34.5"), ("CB-007", "56.5"), ("HS-310", "129.99"), ("MN-270", "1874.50"),
        ("DK-015", "249.00"), ("PD-002", "12.75"), ("WC-480", "74.9"),
    ];

    private static readonly string[] _notes =
    [
        "Deliver after 6pm", "Leave at reception\\nRing twice", "Call on arrival", "Fragile \\u2014 handle with care",
        "Side door, code 4417", "No signature needed",
    ];

    private static readonly string[] _cities = ["Madrid", "Valencia", "Sevilla", "Bilbao", "Zaragoza", "Málaga"];

    private static string BuildOrders()
    {
        var sb = new StringBuilder(200 * 1024);
        sb.Append("{\n  \"orders\": [\n");
        var seed = 0x2C41u;
        for (var i = 0; i < OrderCount; i++)
        {
            Order(sb, i, ref seed);
            sb.Append(i < OrderCount - 1 ? ",\n" : "\n");
        }

        sb.Append("  ],\n");
        sb.Append("  \"page\": {\n    \"size\": 248,\n    \"next_cursor\": \"b3JkXzlmMmM0MQ==\",\n    \"has_more\": true\n  },\n");
        sb.Append("  \"meta\": {\n    \"request_id\": \"req_01JE6YB3Q8K2T7M4ZP9W0X5N1C\",\n    \"billing_email\": \"billing@example.com\"\n  }\n}\n");
        return sb.ToString();
    }

    // A tiny linear congruential generator: the same "random" orders on every run and every OS.
    private static int Next(ref uint seed, int max)
    {
        seed = (seed * 1664525u) + 1013904223u;
        return (int)((seed >> 8) % (uint)max);
    }

    private static void Order(StringBuilder sb, int i, ref uint seed)
    {
        var first = i == 0;
        var id = first ? "ord_9f2c41" : $"ord_{Next(ref seed, 0xFFFFFF):x6}";
        var customerId = first ? 48213 : 40000 + Next(ref seed, 9999);
        var email = first ? "ana.ruiz@example.com" : $"{_first[Next(ref seed, _first.Length)]}.{_last[Next(ref seed, _last.Length)]}@example.com";
        var day = first ? 1 : 1 + Next(ref seed, 28);
        var created = first ? "2026-12-01T09:14:22Z" : $"2026-11-{day:00}T{Next(ref seed, 24):00}:{Next(ref seed, 60):00}:{Next(ref seed, 60):00}Z";
        var optIn = first ? "false" : Next(ref seed, 2) == 0 ? "true" : "false";
        var phone = first || Next(ref seed, 3) == 0 ? "null" : $"\"+34 6{Next(ref seed, 100):00} {Next(ref seed, 1000):000} {Next(ref seed, 1000):000}\"";

        sb.Append("    {\n");
        sb.Append("      \"id\": \"").Append(id).Append("\",\n");
        sb.Append("      \"created_at\": \"").Append(created).Append("\",\n");
        sb.Append("      \"customer\": {\n");
        sb.Append("        \"id\": ").Append(customerId.ToString(CultureInfo.InvariantCulture)).Append(",\n");
        sb.Append("        \"email\": \"").Append(email).Append("\",\n");
        sb.Append("        \"marketing_opt_in\": ").Append(optIn).Append(",\n");
        sb.Append("        \"phone\": ").Append(phone).Append('\n');
        sb.Append("      },\n");

        sb.Append("      \"items\": [\n");
        var items = first ? 3 : 1 + Next(ref seed, 3);
        for (var k = 0; k < items; k++)
        {
            var (sku, price) = first ? _products[k] : _products[Next(ref seed, _products.Length)];
            var qty = first ? (k == 1 ? 2 : 1) : 1 + Next(ref seed, 4);
            sb.Append("        { \"sku\": \"").Append(sku).Append("\", \"qty\": ").Append(qty.ToString(CultureInfo.InvariantCulture))
                .Append(", \"unit_price\": ").Append(price).Append(" }").Append(k < items - 1 ? ",\n" : "\n");
        }

        sb.Append("      ],\n");
        var notes = first ? "Leave at reception\\nRing twice" : _notes[Next(ref seed, _notes.Length)];
        sb.Append("      \"notes\": \"").Append(notes).Append("\",\n");
        var gift = first ? "\"She said \\\"surprise!\\\"\"" : Next(ref seed, 5) == 0 ? "\"Happy birthday!\"" : "null";
        sb.Append("      \"gift_message\": ").Append(gift).Append(",\n");
        var total = first ? 21450 : 1000 + Next(ref seed, 300000);
        sb.Append("      \"total_cents\": ").Append(total.ToString(CultureInfo.InvariantCulture)).Append(",\n");

        sb.Append("      \"shipping\": {\n");
        sb.Append("        \"method\": \"").Append(first ? "courier" : Next(ref seed, 2) == 0 ? "courier" : "standard").Append("\",\n");
        sb.Append("        \"city\": \"").Append(first ? "Madrid" : _cities[Next(ref seed, _cities.Length)]).Append("\",\n");
        sb.Append("        \"postal_code\": \"").Append(first ? "28004" : (10000 + Next(ref seed, 40000)).ToString(CultureInfo.InvariantCulture)).Append("\",\n");
        sb.Append("        \"eta\": \"2026-12-").Append((first ? 3 : 2 + Next(ref seed, 20)).ToString("00", CultureInfo.InvariantCulture)).Append("\"\n");
        sb.Append("      },\n");

        sb.Append("      \"_links\": {\n");
        sb.Append("        \"self\": { \"href\": \"/v1/orders/").Append(id).Append("\" },\n");
        sb.Append("        \"customer\": { \"href\": \"/v1/customers/").Append(customerId.ToString(CultureInfo.InvariantCulture)).Append("\" }\n");
        sb.Append("      }\n");
        sb.Append("    }");
    }
}
