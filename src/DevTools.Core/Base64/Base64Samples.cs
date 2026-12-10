using System.Buffers;
using System.Globalization;
using System.Text;

namespace DevTools.Core.Base64;

/// <summary>The sample behind "Try a sample" and the example texts from the mockup, shared with the tests.</summary>
public static class Base64Samples
{
    /// <summary>Name shown above the input for the PDF sample.</summary>
    public const string InvoiceFileName = "invoice_INV-2026-1187.b64";

    /// <summary>The mockup's error example: a JWT pasted with a stray <c>#</c> at line 2, column 21.</summary>
    public const string ErrorExample = "eyJhbGciOiJSUzI1NiIsImtpZCI6Imsx\nLXByb2QtMjAyNi0xMiJ9#eyJzdWIiOiJ1c3JfMDFKRThRNE0yVCJ9";

    /// <summary>The mockup's "Encode text" example.</summary>
    public const string JwtPayload = "{\n  \"sub\": \"usr_01JE8Q4M2T\",\n  \"scope\": \"orders:read orders:write\",\n  \"exp\": 1796208077\n}";

    // DEV NOTE: Lazy<T> runs the factory once, on first use, and is thread-safe — Go's sync.OnceValue. It also
    // sidesteps C#'s "static fields initialise in text order" trap.
    private static readonly Lazy<byte[]> _invoicePdf = new(BuildInvoicePdf);
    private static readonly Lazy<string> _invoiceBase64 = new(() => Base64Codec.Encode(_invoicePdf.Value, new EncodeOptions(WrapAt: 76)));

    /// <summary>A small, valid two-page PDF built in code (no binary file in the repository).</summary>
    public static byte[] InvoicePdf => _invoicePdf.Value;

    /// <summary><see cref="InvoicePdf"/> as standard Base64, wrapped at 76 characters like an API response or e-mail.</summary>
    public static string InvoiceBase64 => _invoiceBase64.Value;

    // A PDF is a list of numbered objects, then a table ("xref") with each object's byte offset, then a trailer that
    // names the root object. The offsets must be exact, so they are recorded while writing.
    private static byte[] BuildInvoicePdf()
    {
        string[] page1 =
        [
            "BT /F1 22 Tf 72 760 Td (Invoice INV-2026-1187) Tj ET",
            "BT /F1 11 Tf 72 730 Td (Northwind Tooling Ltd. - issued 2026-12-01) Tj ET",
            "BT /F1 11 Tf 72 690 Td (1 x DevTools desktop licence .......... 89.00) Tj ET",
            "BT /F1 11 Tf 72 672 Td (2 x Priority support, month ........... 48.00) Tj ET",
            "BT /F1 12 Tf 72 640 Td (Total due: 137.00 EUR) Tj ET",
        ];
        string[] page2 =
        [
            "BT /F1 14 Tf 72 760 Td (Payment terms) Tj ET",
            "BT /F1 11 Tf 72 735 Td (Payable within 30 days. Thank you for your business.) Tj ET",
        ];

        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 7 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream(string.Join('\n', page1)),
            Stream(string.Join('\n', page2)),
        ];

        var pdf = new ArrayBufferWriter<byte>();
        void Write(string text) => pdf.Write(Encoding.Latin1.GetBytes(text));

        Write("%PDF-1.7\n");
        // A comment of four bytes above 127 tells tools the file is binary (the PDF specification recommends it).
        pdf.Write((ReadOnlySpan<byte>)[(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

        var offsets = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = pdf.WrittenCount;
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.WrittenCount;
        Write($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        Write($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.WrittenSpan.ToArray();

        static string Stream(string content) => $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";
    }
}
