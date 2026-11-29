using System.Text;

namespace GestionCarp.Core.Metadata;

/// <summary>
/// Lee lo básico de un MKV/WebM (formato EBML): título, fecha, duración, resolución y etiquetas
/// (TITLE, ARTIST, DATE_RELEASED…). Salta los bloques de vídeo sin leerlos, así que es rápido.
/// </summary>
internal static class MatroskaReader
{
    private const uint Ebml = 0x1A45DFA3, Segment = 0x18538067, Info = 0x1549A966, Tracks = 0x1654AE6B, Tags = 0x1254C367;
    private const uint Cluster = 0x1F43B675, Title = 0x7BA9, DateUtc = 0x4461, Duration = 0x4489, TimecodeScale = 0x2AD7B1;
    private const uint TrackEntry = 0xAE, Video = 0xE0, PixelWidth = 0xB0, PixelHeight = 0xBA;
    private const uint Tag = 0x7373, SimpleTag = 0x67C8, TagName = 0x45A3, TagString = 0x4487;
    private const int MaxElement = 4 * 1024 * 1024;

    public static MediaMetadata Read(string path)
    {
        using var fs = File.OpenRead(path);
        if (ReadId(fs) != Ebml) return MediaMetadata.Empty;
        long headerSize = ReadSize(fs);
        fs.Seek(headerSize, SeekOrigin.Current);
        if (ReadId(fs) != Segment) return MediaMetadata.Empty;
        long segmentSize = ReadSize(fs);
        long segmentEnd = segmentSize < 0 ? fs.Length : Math.Min(fs.Length, fs.Position + segmentSize);

        string? title = null;
        DateTime? date = null;
        double? duration = null;
        long scale = 1_000_000;
        int? width = null, height = null;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        while (fs.Position < segmentEnd - 2)
        {
            uint id = ReadId(fs);
            long size = ReadSize(fs);
            if (size < 0) break; // tamaño desconocido (grabación en directo): no se puede saltar
            long next = fs.Position + size;
            if (id is Info or Tracks or Tags && size <= MaxElement)
            {
                var data = new byte[size];
                fs.ReadExactly(data);
                switch (id)
                {
                    case Info:
                        foreach (var (cid, s, l) in Children(data, 0, data.Length))
                        {
                            if (cid == Title) title = Utf8(data, s, l);
                            else if (cid == DateUtc && l == 8) date = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(Int(data, s, l) / 100).ToLocalTime();
                            else if (cid == Duration) duration = Float(data, s, l);
                            else if (cid == TimecodeScale) scale = Int(data, s, l);
                        }
                        break;
                    case Tracks:
                        foreach (var (cid, s, l) in Children(data, 0, data.Length))
                            if (cid == TrackEntry && width is null)
                                foreach (var (tid, ts, tl) in Children(data, s, s + l))
                                    if (tid == Video)
                                        foreach (var (vid, vs, vl) in Children(data, ts, ts + tl))
                                        {
                                            if (vid == PixelWidth) width = (int)Int(data, vs, vl);
                                            else if (vid == PixelHeight) height = (int)Int(data, vs, vl);
                                        }
                        break;
                    case Tags:
                        foreach (var (cid, s, l) in Children(data, 0, data.Length))
                            if (cid == Tag)
                                foreach (var (sid, ss, sl) in Children(data, s, s + l))
                                    if (sid == SimpleTag)
                                    {
                                        string? name = null, value = null;
                                        foreach (var (nid, ns, nl) in Children(data, ss, ss + sl))
                                        {
                                            if (nid == TagName) name = Utf8(data, ns, nl);
                                            else if (nid == TagString) value = Utf8(data, ns, nl);
                                        }
                                        if (name is not null && value is not null) tags.TryAdd(name, value);
                                    }
                        break;
                }
            }
            if (next > fs.Length || next <= fs.Position - size) break;
            fs.Position = next;
        }

        string? Tagged(string key) => tags.TryGetValue(key, out var v) && v.Trim().Length > 0 ? v.Trim() : null;
        int? year = null;
        string? released = Tagged("DATE_RELEASED") ?? Tagged("DATE_RECORDED");
        if (released is { Length: >= 4 } && int.TryParse(released[..4], out int y) && y is >= 1800 and <= 2200) year = y;

        return new MediaMetadata
        {
            Title = Tagged("TITLE") ?? (string.IsNullOrWhiteSpace(title) ? null : title.Trim()),
            Artist = Tagged("ARTIST"),
            Album = Tagged("ALBUM"),
            Genre = Tagged("GENRE"),
            Year = year,
            DateTaken = date,
            Width = width,
            Height = height,
            Duration = duration is double d && d > 0 ? TimeSpan.FromTicks((long)(d * scale / 100)) : null,
        };
    }

    // ---------- EBML ----------

    private static uint ReadId(Stream s)
    {
        int first = s.ReadByte();
        if (first <= 0) throw new EndOfStreamException();
        int length = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : 0;
        if (length == 0) throw new InvalidDataException("EBML id");
        uint id = (uint)first;
        for (int i = 1; i < length; i++) id = (id << 8) | (uint)ReadByte(s);
        return id;
    }

    /// <summary>Tamaño de un elemento; -1 si es «desconocido».</summary>
    private static long ReadSize(Stream s)
    {
        int first = ReadByte(s);
        int length = 1;
        while (length <= 8 && (first & (0x80 >> (length - 1))) == 0) length++;
        if (length > 8) throw new InvalidDataException("EBML size");
        long value = first & (0xFF >> length);
        bool allOnes = value == (0xFF >> length);
        for (int i = 1; i < length; i++)
        {
            int b = ReadByte(s);
            allOnes &= b == 0xFF;
            value = (value << 8) | (uint)b;
        }
        return allOnes ? -1 : value;
    }

    private static int ReadByte(Stream s)
    {
        int b = s.ReadByte();
        return b < 0 ? throw new EndOfStreamException() : b;
    }

    /// <summary>Elementos hijos dentro de un trozo ya leído: (id, inicio de datos, longitud).</summary>
    private static IEnumerable<(uint Id, int Start, int Length)> Children(byte[] data, int start, int end)
    {
        int pos = start;
        while (pos < end)
        {
            using var ms = new MemoryStream(data, pos, end - pos, writable: false);
            uint id;
            long size;
            try
            {
                id = ReadId(ms);
                size = ReadSize(ms);
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
            {
                yield break;
            }
            int dataStart = pos + (int)ms.Position;
            if (size < 0 || dataStart + size > end) yield break;
            yield return (id, dataStart, (int)size);
            pos = dataStart + (int)size;
        }
    }

    private static long Int(byte[] d, int start, int length)
    {
        long v = 0;
        for (int i = 0; i < length && i < 8; i++) v = (v << 8) | d[start + i];
        return v;
    }

    private static double? Float(byte[] d, int start, int length)
    {
        if (length == 4) return BitConverter.Int32BitsToSingle((int)Int(d, start, 4));
        if (length == 8) return BitConverter.Int64BitsToDouble(Int(d, start, 8));
        return null;
    }

    private static string Utf8(byte[] d, int start, int length) => Encoding.UTF8.GetString(d, start, length).TrimEnd('\0');
}
