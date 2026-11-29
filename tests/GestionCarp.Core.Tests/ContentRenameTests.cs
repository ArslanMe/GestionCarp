using System.IO.Compression;
using System.Text;
using GestionCarp.Core.Metadata;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Rename.Rules;

namespace GestionCarp.Core.Tests;

public class ContentRenameTests
{
    [Theory]
    [InlineData("The.Matrix.1999.1080p.BluRay.x264-GRUPO", "The Matrix", 1999, "1080p")]
    [InlineData("Inception (2010) [720p] WEB-DL", "Inception", 2010, "720p")]
    [InlineData("el_laberinto_del_fauno_2006_dvdrip_xvid", "El Laberinto Del Fauno", 2006, null)]
    [InlineData("2001.A.Space.Odyssey.1968.2160p.UHD.BluRay", "2001 A Space Odyssey", 1968, "2160p")]
    [InlineData("[SubsPlease] Mi Pelicula 2023 1080p", "Mi Pelicula", 2023, "1080p")]
    [InlineData("Breaking.Bad.S01E02.720p.HDTV", "Breaking Bad", null, "720p")]
    [InlineData("Vacaciones en la playa", "Vacaciones en la playa", null, null)]
    public void ParsesReleaseNames(string name, string title, int? year, string? quality)
    {
        var info = ReleaseName.Parse(name);
        Assert.Equal(title, info.Title);
        Assert.Equal(year, info.Year);
        Assert.Equal(quality, info.Quality);
    }

    [Fact]
    public void ReadsMatroskaTitleResolutionAndDuration()
    {
        using var t = new TempFolder();
        string path = t.Combine("video.mkv");
        File.WriteAllBytes(path, MatroskaSample("Mi película", 1920, 1080, durationMs: 5_400_000));
        var meta = MetadataReader.Read(path);
        Assert.Equal("Mi película", meta.Title);
        Assert.Equal(1920, meta.Width);
        Assert.Equal(1080, meta.Height);
        Assert.Equal(TimeSpan.FromMinutes(90), meta.Duration);
    }

    [Fact]
    public void ReadsOfficeEpubAndPdfProperties()
    {
        using var t = new TempFolder();
        string docx = t.Combine("doc1.docx");
        using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
        {
            Write(zip, "docProps/core.xml", """
                <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
                  xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/">
                  <dc:title>Informe anual</dc:title><dc:creator>Ana Pérez</dc:creator>
                  <dcterms:created>2024-03-05T10:00:00Z</dcterms:created></cp:coreProperties>
                """);
            Write(zip, "docProps/app.xml", """<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Pages>12</Pages></Properties>""");
        }
        var word = MetadataReader.Read(docx);
        Assert.Equal("Informe anual", word.Title);
        Assert.Equal("Ana Pérez", word.Author);
        Assert.Equal(12, word.Pages);
        Assert.Equal(2024, word.DateTaken!.Value.Year);

        string epub = t.Combine("libro.epub");
        using (var zip = ZipFile.Open(epub, ZipArchiveMode.Create))
        {
            Write(zip, "META-INF/container.xml", """<container><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>""");
            Write(zip, "OEBPS/content.opf", """
                <package xmlns:dc="http://purl.org/dc/elements/1.1/"><metadata>
                <dc:title>Cien años de soledad</dc:title><dc:creator>Gabriel García Márquez</dc:creator><dc:date>1967</dc:date>
                </metadata></package>
                """);
        }
        var book = MetadataReader.Read(epub);
        Assert.Equal("Cien años de soledad", book.Title);
        Assert.Equal("Gabriel García Márquez", book.Author);
        Assert.Equal(1967, book.Year);

        string pdf = t.Combine("scan001.pdf");
        File.WriteAllBytes(pdf, Encoding.Latin1.GetBytes(
            "%PDF-1.4\n1 0 obj << /Title (Contrato de alquiler \\(firmado\\)) /Author <FEFF004C0075006900730061> /CreationDate (D:20230715143000+02'00') >> endobj\ntrailer << /Info 1 0 R >>\n%%EOF"));
        var doc = MetadataReader.Read(pdf);
        Assert.Equal("Contrato de alquiler (firmado)", doc.Title);
        Assert.Equal("Luisa", doc.Author);
        Assert.Equal(new DateTime(2023, 7, 15, 14, 30, 0), doc.DateTaken);
    }

    [Fact]
    public void RuleUsesContentWithAlternativesAndMovieNames()
    {
        using var t = new TempFolder();
        var movie = t.File("The.Matrix.1999.1080p.BluRay.x264-GRUPO.mkv", "no es un mkv de verdad");
        var plain = t.File("notas.txt", "x");

        string Apply(string template, string path, bool skip = false)
        {
            var rule = new MetadataRule { Template = template, SkipMissing = skip };
            var rows = RenamePlanner.Plan(new[] { new RenameItem(path, false) }, new RenameRule[] { rule });
            return rows[0].Status == RenameStatus.Error ? "ERROR" : Path.GetFileNameWithoutExtension(rows[0].TargetPath);
        }

        Assert.Equal("The Matrix (1999) [1080p]", Apply("{titulo} ({año}) [{calidad}]", movie));
        Assert.Equal("notas", Apply("{titulo|nombre}", plain));                // sin título: el nombre
        Assert.Equal("ERROR", Apply("{autor} - {titulo}", plain));             // falta el dato → en rojo
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    // ---------- MKV mínimo ----------

    private static byte[] MatroskaSample(string title, int width, int height, double durationMs)
    {
        byte[] info = Concat(
            Element(0x2AD7B1, UInt(1_000_000)),
            Element(0x4489, BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(durationMs)).Reverse().ToArray()),
            Element(0x7BA9, Encoding.UTF8.GetBytes(title)));
        byte[] video = Element(0xE0, Concat(Element(0xB0, UInt(width)), Element(0xBA, UInt(height))));
        byte[] tracks = Element(0xAE, Concat(Element(0xD7, UInt(1)), video));
        byte[] cluster = Element(0x1F43B675, new byte[5000]);                 // «vídeo» que se salta
        byte[] segment = Concat(Element(0x1549A966, info), Element(0x1654AE6B, tracks), cluster);
        return Concat(Element(0x1A45DFA3, Element(0x4282, Encoding.ASCII.GetBytes("matroska"))), Element(0x18538067, segment));
    }

    private static byte[] Element(uint id, byte[] data)
    {
        var idBytes = BitConverter.GetBytes(id).Reverse().SkipWhile(b => b == 0).ToArray();
        // Tamaño en 8 bytes (0x01 + 7 bytes), válido en EBML.
        var size = new byte[8];
        size[0] = 0x01;
        long length = data.Length;
        for (int i = 7; i >= 1; i--) { size[i] = (byte)(length & 0xFF); length >>= 8; }
        return Concat(idBytes, size, data);
    }

    private static byte[] UInt(long value) => BitConverter.GetBytes(value).Reverse().SkipWhile(b => b == 0).DefaultIfEmpty((byte)0).ToArray();

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
