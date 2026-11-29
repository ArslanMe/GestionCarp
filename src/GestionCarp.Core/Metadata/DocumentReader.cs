using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GestionCarp.Core.Metadata;

/// <summary>Título, autor y fecha de documentos: PDF, Office (docx/xlsx/pptx), OpenDocument y EPUB.</summary>
internal static class DocumentReader
{
    // ---------- Office Open XML (Word, Excel, PowerPoint) ----------

    public static MediaMetadata ReadOfficeOpenXml(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var core = Load(zip, "docProps/core.xml");
        var app = Load(zip, "docProps/app.xml");
        return new MediaMetadata
        {
            Title = Value(core, "title"),
            Author = Value(core, "creator"),
            DateTaken = Date(Value(core, "created")),
            Pages = int.TryParse(Value(app, "Pages"), NumberStyles.None, CultureInfo.InvariantCulture, out int pages) && pages > 0 ? pages : null,
        };
    }

    // ---------- OpenDocument (LibreOffice) ----------

    public static MediaMetadata ReadOpenDocument(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var meta = Load(zip, "meta.xml");
        return new MediaMetadata
        {
            Title = Value(meta, "title"),
            Author = Value(meta, "initial-creator") ?? Value(meta, "creator"),
            DateTaken = Date(Value(meta, "creation-date")),
            Pages = int.TryParse(meta?.Descendants().FirstOrDefault(e => e.Name.LocalName == "document-statistic")
                ?.Attributes().FirstOrDefault(a => a.Name.LocalName == "page-count")?.Value, out int pages) && pages > 0 ? pages : null,
        };
    }

    // ---------- EPUB ----------

    public static MediaMetadata ReadEpub(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var container = Load(zip, "META-INF/container.xml");
        string? opfPath = container?.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
        var opf = opfPath is null ? null : Load(zip, opfPath);
        string? date = Value(opf, "date");
        return new MediaMetadata
        {
            Title = Value(opf, "title"),
            Author = Value(opf, "creator"),
            DateTaken = Date(date),
            Year = date is { Length: >= 4 } && int.TryParse(date[..4], out int y) && y is > 1000 and < 3000 ? y : null,
        };
    }

    private static XDocument? Load(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(entryName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length > 4 * 1024 * 1024) return null;
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static string? Value(XDocument? doc, string localName)
    {
        string? text = doc?.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static DateTime? Date(string? text)
        => text is not null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToLocalTime() : null;

    // ---------- PDF ----------

    /// <summary>
    /// Busca el diccionario /Info (Title, Author, CreationDate) y, si no está (PDF modernos lo comprimen),
    /// los metadatos XMP, que suelen ir sin comprimir. Solo lee el principio y el final del archivo.
    /// </summary>
    public static MediaMetadata ReadPdf(string path)
    {
        string text;
        using (var fs = File.OpenRead(path))
        {
            var head = new byte[Math.Min(fs.Length, 2 * 1024 * 1024)];
            fs.ReadExactly(head);
            if (head.Length < 5 || Encoding.ASCII.GetString(head, 0, 5) != "%PDF-") return MediaMetadata.Empty;
            byte[] tail = Array.Empty<byte>();
            if (fs.Length > head.Length)
            {
                long start = Math.Max(head.Length, fs.Length - 512 * 1024);
                fs.Position = start;
                tail = new byte[fs.Length - start];
                fs.ReadExactly(tail);
            }
            text = Encoding.Latin1.GetString(head) + "\n" + Encoding.Latin1.GetString(tail);
        }

        string? title = PdfString(text, "Title");
        string? author = PdfString(text, "Author");
        DateTime? created = PdfDate(PdfString(text, "CreationDate"));

        // XMP: <dc:title><rdf:Alt><rdf:li …>Título</rdf:li>
        title ??= Xmp(text, "dc:title");
        author ??= Xmp(text, "dc:creator");
        created ??= Date(Regex.Match(text, @"<xmp:CreateDate>([^<]+)</xmp:CreateDate>").Groups[1].Value is { Length: > 0 } x ? x : null);

        return new MediaMetadata { Title = Clean(title), Author = Clean(author), DateTaken = created };
    }

    private static string? Clean(string? value)
    {
        if (value is null) return null;
        value = value.Trim();
        // Títulos que ponen los programas por defecto y no dicen nada.
        if (value.Length == 0 || value.Equals("untitled", StringComparison.OrdinalIgnoreCase) || value.StartsWith("Microsoft Word - ", StringComparison.OrdinalIgnoreCase))
            return value.StartsWith("Microsoft Word - ", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(value[17..]) : null;
        return value;
    }

    private static string? PdfString(string text, string key)
    {
        var m = Regex.Match(text, @"/" + key + @"\s*(\((?<lit>(?:\\.|[^\\)])*)\)|<(?<hex>[0-9A-Fa-f\s]*)>)");
        if (!m.Success) return null;
        byte[] bytes;
        if (m.Groups["hex"].Success)
        {
            string hex = Regex.Replace(m.Groups["hex"].Value, @"\s", "");
            if (hex.Length % 2 == 1) hex += "0";
            bytes = Convert.FromHexString(hex);
        }
        else
        {
            bytes = Unescape(m.Groups["lit"].Value);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Latin1.GetString(bytes);
    }

    private static byte[] Unescape(string literal)
    {
        var bytes = new List<byte>(literal.Length);
        for (int i = 0; i < literal.Length; i++)
        {
            char c = literal[i];
            if (c != '\\' || i + 1 >= literal.Length) { bytes.Add((byte)c); continue; }
            char n = literal[++i];
            switch (n)
            {
                case 'n': bytes.Add((byte)'\n'); break;
                case 'r': bytes.Add((byte)'\r'); break;
                case 't': bytes.Add((byte)'\t'); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case >= '0' and <= '7':
                    int value = n - '0';
                    for (int k = 0; k < 2 && i + 1 < literal.Length && literal[i + 1] is >= '0' and <= '7'; k++) value = value * 8 + (literal[++i] - '0');
                    bytes.Add((byte)value);
                    break;
                default: bytes.Add((byte)n); break; // \( \) \\
            }
        }
        return bytes.ToArray();
    }

    /// <summary>«D:20230715143000+02'00'» → fecha.</summary>
    private static DateTime? PdfDate(string? text)
    {
        if (text is null) return null;
        var m = Regex.Match(text, @"(\d{4})(\d{2})?(\d{2})?(\d{2})?(\d{2})?(\d{2})?");
        if (!m.Success) return null;
        int Part(int g, int def) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : def;
        try { return new DateTime(Part(1, 1), Part(2, 1), Part(3, 1), Part(4, 0), Part(5, 0), Part(6, 0)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string? Xmp(string text, string tag)
    {
        var m = Regex.Match(text, "<" + tag + @"\b[^>]*>.*?<rdf:li[^>]*>(?<v>[^<]+)</rdf:li>", RegexOptions.Singleline);
        if (!m.Success) return null;
        // XMP va en UTF-8; se leyó como Latin-1, así que se convierte.
        return System.Net.WebUtility.HtmlDecode(Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(m.Groups["v"].Value)));
    }
}
