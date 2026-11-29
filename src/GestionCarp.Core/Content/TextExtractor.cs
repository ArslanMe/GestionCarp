using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GestionCarp.Core.Preview;

namespace GestionCarp.Core.Content;

/// <summary>
/// Saca el texto de dentro de los archivos, sin librerías externas: PDF (incluidos los comprimidos y con tablas
/// de caracteres ToUnicode), Word, Excel, PowerPoint, LibreOffice, EPUB, HTML, texto y subtítulos.
/// Es «lo mejor posible»: los PDF escaneados (solo imagen) no tienen texto que sacar.
/// </summary>
public static class TextExtractor
{
    public const int MaxChars = 400_000;
    private const long MaxPdfBytes = 80L * 1024 * 1024;
    private const long MaxTextBytes = 8L * 1024 * 1024;

    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm", ".odt", ".ods", ".odp", ".epub",
        ".txt", ".md", ".csv", ".log", ".nfo", ".rtf", ".html", ".htm", ".xml", ".json",
        ".srt", ".ass", ".ssa", ".vtt", ".sub",
    };

    /// <summary>Imágenes que se pueden leer con OCR (si está activado).</summary>
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".gif", ".heic", ".webp",
    };

    /// <summary>
    /// Reconocimiento de texto (OCR) para imágenes y PDF escaneados. Lo pone la aplicación (usa el de Windows);
    /// null = sin OCR.
    /// </summary>
    public static Func<string, string>? OcrFallback { get; set; }

    public static bool Supports(string path)
        => Extensions.Contains(Path.GetExtension(path)) || (OcrFallback is not null && ImageExtensions.Contains(Path.GetExtension(path)));

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));

    /// <summary>El texto del archivo, o "" si no tiene o no se puede leer.</summary>
    public static string Extract(string path)
    {
        string text = ExtractWithoutOcr(path);
        // PDF escaneado (sin texto) o imagen: se intenta con OCR.
        if (text.Trim().Length < 20 && OcrFallback is { } ocr && (IsImage(path) || Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                string recognized = ocr(path) ?? "";
                if (recognized.Trim().Length > text.Trim().Length) text = recognized;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // El OCR de Windows puede fallar con archivos raros: se queda sin texto.
            }
        }
        return text.Length > MaxChars ? text[..MaxChars] : text;
    }

    /// <summary>El texto que trae el archivo (sin reconocer imágenes).</summary>
    public static string ExtractWithoutOcr(string path)
    {
        if (IsImage(path)) return "";
        try
        {
            string text = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".pdf" => Pdf(path),
                ".docx" or ".docm" => Zip(path, e => e.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase)
                                                    && Regex.IsMatch(e.Name, @"^(document|header\d*|footer\d*|footnotes)\.xml$", RegexOptions.IgnoreCase)),
                ".xlsx" or ".xlsm" => Zip(path, e => e.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase)),
                ".pptx" or ".pptm" => Zip(path, e => Regex.IsMatch(e.FullName, @"^ppt/(slides|notesSlides)/[^/]+\.xml$", RegexOptions.IgnoreCase)),
                ".odt" or ".ods" or ".odp" => Zip(path, e => e.FullName.Equals("content.xml", StringComparison.OrdinalIgnoreCase)),
                ".epub" => Epub(path),
                ".html" or ".htm" => Html(PlainText(path)),
                ".rtf" => Rtf(PlainText(path)),
                _ => PlainText(path),
            };
            return text.Length > MaxChars ? text[..MaxChars] : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException
                                       or ArgumentException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            return "";
        }
    }

    /// <summary>Archivos de texto: solo el principio si son enormes (registros de miles de MB).</summary>
    private static string PlainText(string path)
        => FilePreview.ReadText(path, new FileInfo(path).Length > MaxTextBytes ? MaxChars / 4 : MaxChars);

    // ---------- XML de Office / OpenDocument ----------

    private static string Zip(string path, Func<ZipArchiveEntry, bool> wanted)
    {
        using var zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries.Where(wanted).OrderBy(e => e.FullName, Common.NaturalStringComparer.Instance))
        {
            if (entry.Length > 50 * 1024 * 1024) continue;
            using var stream = entry.Open();
            sb.AppendLine(XmlText(XDocument.Load(stream)));
            if (sb.Length > MaxChars) break;
        }
        return sb.ToString();
    }

    /// <summary>Texto de un XML respetando párrafos (w:p, a:p, text:p, si de Excel…): dentro se junta sin espacios.</summary>
    public static string XmlText(XDocument doc)
    {
        var paragraphs = doc.Descendants().Where(e => e.Name.LocalName is "p" or "si" or "h").ToList();
        if (paragraphs.Count == 0) return string.Join(" ", doc.DescendantNodes().OfType<XText>().Select(t => t.Value));
        var sb = new StringBuilder();
        foreach (var p in paragraphs)
        {
            if (p.Ancestors().Any(a => a.Name.LocalName is "p" or "si" or "h")) continue; // párrafos anidados: ya contados
            foreach (var node in p.DescendantNodes())
            {
                if (node is XText t) sb.Append(t.Value);
                else if (node is XElement { Name.LocalName: "tab" or "s" }) sb.Append(' ');
                else if (node is XElement { Name.LocalName: "br" or "line-break" }) sb.Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string Epub(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => Regex.IsMatch(e.Name, @"\.(x?html?)$", RegexOptions.IgnoreCase))
                     .OrderBy(e => e.FullName, Common.NaturalStringComparer.Instance))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            sb.AppendLine(Html(reader.ReadToEnd()));
            if (sb.Length > MaxChars) break;
        }
        return sb.ToString();
    }

    public static string Html(string html)
    {
        html = Regex.Replace(html, @"<(script|style|head)\b.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<(br|/p|/div|/h\d|/li|/tr)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<[^>]+>", " ");
        return WebUtility.HtmlDecode(html);
    }

    private static string Rtf(string rtf)
    {
        // Lo justo para buscar: quita grupos de control, comandos y llaves; convierte \'e1 y \u225?.
        rtf = Regex.Replace(rtf, @"\{\\\*[^{}]*\}", " ");
        rtf = Regex.Replace(rtf, @"\\'([0-9a-fA-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        rtf = Regex.Replace(rtf, @"\\u(-?\d+)\??", m => ((char)(short)int.Parse(m.Groups[1].Value)).ToString());
        rtf = Regex.Replace(rtf, @"\\(par|line)\b", "\n");
        rtf = Regex.Replace(rtf, @"\\[a-zA-Z]+-?\d* ?", "");
        return rtf.Replace("{", "").Replace("}", "");
    }

    // ---------- PDF ----------

    /// <summary>
    /// Recorre los «streams» del PDF: descomprime los FlateDecode, lee las tablas ToUnicode (para fuentes con
    /// códigos propios) y saca el texto de los operadores Tj, TJ, ' y ".
    /// </summary>
    public static string Pdf(string path)
    {
        if (new FileInfo(path).Length > MaxPdfBytes) return "";
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 8 || Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-") return "";
        string raw = Encoding.Latin1.GetString(bytes);

        var cmap = new Dictionary<int, string>();
        bool twoByte = false;
        var contents = new List<string>();

        int pos = 0;
        while ((pos = raw.IndexOf("stream", pos, StringComparison.Ordinal)) >= 0)
        {
            if (pos >= 3 && raw.AsSpan(pos - 3, 3).SequenceEqual("end")) { pos += 6; continue; }
            int dataStart = pos + 6;
            if (dataStart < raw.Length && raw[dataStart] == '\r') dataStart++;
            if (dataStart < raw.Length && raw[dataStart] == '\n') dataStart++;
            int end = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
            if (end < 0) break;
            int objStart = raw.LastIndexOf(" obj", pos, Math.Min(pos, 4096), StringComparison.Ordinal);
            string dict = objStart >= 0 ? raw[objStart..pos] : raw[Math.Max(0, pos - 512)..pos];
            pos = end + 9;

            if (dict.Contains("/Image", StringComparison.Ordinal) || dict.Contains("/DCTDecode", StringComparison.Ordinal)
                || dict.Contains("/JPXDecode", StringComparison.Ordinal) || dict.Contains("/FontFile", StringComparison.Ordinal)
                || dict.Contains("/Length1", StringComparison.Ordinal)) continue;

            int length = end - dataStart;
            while (length > 0 && raw[dataStart + length - 1] is '\r' or '\n') length--;
            if (length <= 0) continue;

            string? data;
            if (dict.Contains("/FlateDecode", StringComparison.Ordinal) || dict.Contains("/Fl ", StringComparison.Ordinal))
                data = Inflate(bytes, dataStart, length);
            else if (dict.Contains("/Filter", StringComparison.Ordinal))
                continue; // otros filtros (LZW, ASCII85…): poco habituales en texto, se omiten
            else
                data = raw.Substring(dataStart, length);
            if (data is null) continue;

            if (data.Contains("begincmap", StringComparison.Ordinal)) twoByte |= ParseCMap(data, cmap);
            else if (data.Contains("BT", StringComparison.Ordinal) && (data.Contains("Tj", StringComparison.Ordinal) || data.Contains("TJ", StringComparison.Ordinal)))
                contents.Add(data);
        }

        var sb = new StringBuilder();
        foreach (var content in contents)
        {
            ExtractContent(content, cmap, twoByte, sb);
            if (sb.Length > MaxChars) break;
        }
        return sb.ToString();
    }

    private static string? Inflate(byte[] bytes, int start, int length)
    {
        foreach (bool zlib in new[] { true, false })
        {
            try
            {
                using var input = new MemoryStream(bytes, zlib ? start : start + 2, zlib ? length : length - 2);
                using Stream inflater = zlib ? new ZLibStream(input, CompressionMode.Decompress) : new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = inflater.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, n);
                    if (output.Length > 64 * 1024 * 1024) break;
                }
                return Encoding.Latin1.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
            catch (InvalidDataException)
            {
            }
        }
        return null;
    }

    /// <summary>Lee «bfchar» y «bfrange» de una tabla ToUnicode. Devuelve true si los códigos son de 2 bytes.</summary>
    private static bool ParseCMap(string data, Dictionary<int, string> map)
    {
        bool twoByte = Regex.IsMatch(data, @"begincodespacerange\s*<[0-9A-Fa-f]{4}>");
        foreach (Match block in Regex.Matches(data, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
            foreach (Match m in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]*)>"))
                map[Convert.ToInt32(m.Groups[1].Value, 16)] = Utf16(m.Groups[2].Value);
        foreach (Match block in Regex.Matches(data, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline))
        {
            foreach (Match m in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(<([0-9A-Fa-f]*)>|\[([^\]]*)\])"))
            {
                int from = Convert.ToInt32(m.Groups[1].Value, 16), to = Convert.ToInt32(m.Groups[2].Value, 16);
                if (to - from > 65535 || to < from) continue;
                if (m.Groups[4].Success)
                {
                    string first = Utf16(m.Groups[4].Value);
                    if (first.Length == 0) continue;
                    for (int code = from; code <= to; code++)
                        map[code] = first[..^1] + (char)(first[^1] + (code - from));
                }
                else
                {
                    var items = Regex.Matches(m.Groups[5].Value, @"<([0-9A-Fa-f]*)>");
                    for (int i = 0; i < items.Count && from + i <= to; i++) map[from + i] = Utf16(items[i].Groups[1].Value);
                }
            }
        }
        return twoByte;
    }

    private static string Utf16(string hex)
    {
        if (hex.Length % 4 != 0) hex = hex.PadRight((hex.Length + 3) / 4 * 4, '0');
        var sb = new StringBuilder(hex.Length / 4);
        for (int i = 0; i + 4 <= hex.Length; i += 4) sb.Append((char)Convert.ToInt32(hex.Substring(i, 4), 16));
        return sb.ToString();
    }

    /// <summary>Recorre un «content stream» y añade el texto de los operadores de texto.</summary>
    private static void ExtractContent(string content, Dictionary<int, string> cmap, bool twoByte, StringBuilder sb)
    {
        var pending = new StringBuilder();
        bool inArray = false;
        int i = 0;
        while (i < content.Length)
        {
            char c = content[i];
            if (c == '(')
            {
                var bytes = ReadLiteral(content, ref i);
                pending.Append(Decode(bytes, cmap, twoByte && cmap.Count > 0 && bytes.Count % 2 == 0 && LooksTwoByte(bytes, cmap)));
                continue;
            }
            if (c == '<' && i + 1 < content.Length && content[i + 1] != '<')
            {
                int close = content.IndexOf('>', i);
                if (close < 0) break;
                string hex = Regex.Replace(content[(i + 1)..close], @"\s", "");
                if (hex.Length % 2 == 1) hex += "0";
                var bytes = new List<byte>(hex.Length / 2);
                for (int k = 0; k + 2 <= hex.Length; k += 2)
                    if (byte.TryParse(hex.AsSpan(k, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b)) bytes.Add(b);
                pending.Append(Decode(bytes, cmap, twoByte && cmap.Count > 0 && bytes.Count % 2 == 0));
                i = close + 1;
                continue;
            }
            if (c == '[') { inArray = true; i++; continue; }
            if (c == ']') { inArray = false; i++; continue; }
            if (c == '%') { while (i < content.Length && content[i] is not '\n' and not '\r') i++; continue; }
            if (char.IsLetter(c) || c is '\'' or '"' or '*')
            {
                int start = i;
                while (i < content.Length && (char.IsLetterOrDigit(content[i]) || content[i] is '\'' or '"' or '*')) i++;
                string op = content[start..i];
                switch (op)
                {
                    case "Tj" or "TJ":
                        sb.Append(pending);
                        pending.Clear();
                        break;
                    case "'" or "\"":
                        sb.Append('\n').Append(pending);
                        pending.Clear();
                        break;
                    case "Td" or "TD" or "T*" or "Tm" or "ET":
                        if (sb.Length > 0 && sb[^1] is not ' ' and not '\n') sb.Append(op == "Td" || op == "Tm" ? ' ' : '\n');
                        break;
                }
                continue;
            }
            if (inArray && (c == '-' || char.IsDigit(c)))
            {
                int start = i;
                i++;
                while (i < content.Length && (char.IsDigit(content[i]) || content[i] == '.')) i++;
                // Un hueco grande dentro de TJ suele ser un espacio entre palabras.
                if (double.TryParse(content.AsSpan(start, i - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double gap)
                    && gap < -180 && pending.Length > 0 && pending[^1] != ' ')
                    pending.Append(' ');
                continue;
            }
            i++;
        }
        sb.Append(pending).Append('\n');
    }

    private static bool LooksTwoByte(List<byte> bytes, Dictionary<int, string> cmap)
        => bytes.Count >= 2 && cmap.ContainsKey((bytes[0] << 8) | bytes[1]);

    private static List<byte> ReadLiteral(string s, ref int i)
    {
        var bytes = new List<byte>();
        int depth = 0;
        i++; // '('
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '\\' && i < s.Length)
            {
                char n = s[i++];
                switch (n)
                {
                    case 'n': bytes.Add(10); break;
                    case 'r': bytes.Add(13); break;
                    case 't': bytes.Add(9); break;
                    case 'b': bytes.Add(8); break;
                    case 'f': bytes.Add(12); break;
                    case '\r': if (i < s.Length && s[i] == '\n') i++; break;
                    case '\n': break;
                    case >= '0' and <= '7':
                        int v = n - '0';
                        for (int k = 0; k < 2 && i < s.Length && s[i] is >= '0' and <= '7'; k++) v = v * 8 + (s[i++] - '0');
                        bytes.Add((byte)v);
                        break;
                    default: bytes.Add((byte)n); break;
                }
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth == 0) break;
                depth--;
            }
            bytes.Add((byte)c);
        }
        return bytes;
    }

    private static string Decode(List<byte> bytes, Dictionary<int, string> cmap, bool twoByte)
    {
        var sb = new StringBuilder(bytes.Count);
        if (twoByte)
        {
            for (int k = 0; k + 1 < bytes.Count; k += 2)
                sb.Append(cmap.TryGetValue((bytes[k] << 8) | bytes[k + 1], out var s) ? s : "");
            return sb.ToString();
        }
        foreach (byte b in bytes)
            sb.Append(cmap.Count > 0 && cmap.TryGetValue(b, out var s) ? s : WinAnsi(b));
        return sb.ToString();
    }

    /// <summary>La codificación más común de las fuentes simples (WinAnsi ≈ Windows-1252).</summary>
    private static string WinAnsi(byte b) => b switch
    {
        0x80 => "€", 0x91 => "‘", 0x92 => "’", 0x93 => "“", 0x94 => "”", 0x96 => "–", 0x97 => "—", 0x85 => "…",
        < 0x20 => " ",
        _ => ((char)b).ToString(),
    };
}
