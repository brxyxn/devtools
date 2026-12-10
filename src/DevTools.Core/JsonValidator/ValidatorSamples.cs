namespace DevTools.Core.JsonValidator;

/// <summary>The sample order and schema from the approved design (the JSON Validator frames in the Penpot design).</summary>
public static class ValidatorSamples
{
    /// <summary>Name the editor shows for the sample.</summary>
    public const string OrderFileName = "orders-9f2c41.json";

    public const string SchemaFileName = "order.schema.json";

    /// <summary>
    /// The mockup's order with its deliberate mistakes: a missing comma after <c>"EUR"</c> (line 13), so it fails at
    /// 14:5; once fixed, <c>"price": "56.50"</c> and the address without <c>country</c> break the sample schema.
    /// </summary>
    // DEV NOTE: a raw string literal ("""…""") keeps backslashes and quotes as typed — like a JS template literal
    // without interpolation, or a Go `backtick` string. The common indentation before the closing """ is removed.
    // ReplaceLineEndings: a Windows checkout (core.autocrlf) gives this file CRLF line ends, and the sample must be the
    // same text (712 B) on every machine. That makes these properties, not consts: a const cannot call a method.
    public static string Order { get; } = """
        {
          "id": "ord_9f2c41",
          "createdAt": "2026-12-01T09:14:22Z",
          "customer": {
            "id": 48213,
            "email": "ana.ruiz@example.com",
            "name": "Ana Ruiz"
          },
          "payment": {
            "method": "card",
            "last4": "4242",
            "amount": 214.5,
            "currency": "EUR"
            "status": "captured",
            "capturedAt": "2026-12-01T09:14:25Z"
          },
          "items": [
            { "sku": "KB-104", "qty": 1, "price": 89.0 },
            { "sku": "MS-220", "qty": 2, "price": 34.5 },
            { "sku": "CB-USB-C", "qty": 1, "price": "56.50" }
          ],
          "shipping": {
            "carrier": "DHL",
            "tracking": "JD014600006281234567",
            "address": { "city": "Madrid", "postalCode": "28013" }
          },
          "notes": "Leave at reception\nRing twice",
          "total": 214.5
        }
        """.ReplaceLineEndings("\n");

    /// <summary>The order with the comma fixed: valid JSON that still breaks <see cref="OrderSchema"/> twice.</summary>
    public static string OrderFixed => Order.Replace("\"EUR\"", "\"EUR\",", StringComparison.Ordinal);

    /// <summary>The mockup's schema for orders (draft 2020-12, local <c>$ref</c>s).</summary>
    public static string OrderSchema { get; } = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["id", "items", "total"],
          "properties": {
            "items": { "type": "array", "items": { "$ref": "#/$defs/item" } },
            "shipping": { "$ref": "#/$defs/shipping" },
            "total": { "type": "number" }
          },
          "$defs": {
            "item": {
              "type": "object",
              "required": ["sku", "qty", "price"],
              "properties": {
                "sku": { "type": "string" },
                "qty": { "type": "integer", "minimum": 1 },
                "price": { "type": "number" }
              }
            },
            "shipping": {
              "type": "object",
              "properties": {
                "address": {
                  "type": "object",
                  "required": ["city", "postalCode", "country"],
                  "properties": {
                    "city": { "type": "string" },
                    "postalCode": { "type": "string" },
                    "country": { "type": "string" }
                  }
                }
              }
            }
          }
        }
        """.ReplaceLineEndings("\n");
}
