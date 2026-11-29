using System.IO.Compression;
using System.Text;
using GestionCarp.Core.Content;
using GestionCarp.Core.Search;

namespace GestionCarp.Core.Tests;

/// <summary>
/// Las pruebas que usan TextExtractor no van en paralelo: OcrHookTests cambia TextExtractor.OcrFallback
/// (estático) y, si coincidieran, otra prueba recibiría el texto falso del OCR.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TextExtractorCollection
{
    public const string Name = "TextExtractor";
}

[Collection(TextExtractorCollection.Name)]
public class ContentSearchTests
{
    private static byte[] Zlib(string text)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(Encoding.Latin1.GetBytes(text));
        return ms.ToArray();
    }

    private static void WritePdf(string path, params (string Dict, byte[] Data)[] streams)
    {
        using var fs = File.Create(path);
        void W(string s) => fs.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.5\n");
        int n = 1;
        foreach (var (dict, data) in streams)
        {
            W($"{n++} 0 obj\n<< {dict} /Length {data.Length} >>\nstream\n");
            fs.Write(data);
            W("\nendstream\nendobj\n");
        }
        W("trailer << >>\n%%EOF");
    }

    [Fact]
    public void ExtractsTextFromSimpleAndCompressedPdfs()
    {
        using var t = new TempFolder();
        string simple = t.Combine("simple.pdf");
        WritePdf(simple, ("", Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 712 Td (Contrato de alquiler) Tj ET BT [(Ca)20(si)-300(ta \\(azul\\))] TJ ET")));
        string text = TextExtractor.Extract(simple);
        Assert.Contains("Contrato de alquiler", text);
        Assert.Contains("Casi ta (azul)", text);

        // Fuente con códigos de 2 bytes y tabla ToUnicode, todo comprimido (lo normal en PDF de Word).
        string cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange " +
                      "2 beginbfchar <0003> <0020> <0010> <00F1> endbfchar 1 beginbfrange <0020> <0039> <0061> endbfrange endcmap end end";
        // «año»: a=0020, ñ=0010, o=0020+14=002E ; espacio=0003 ; «baja»: b=0021 a=0020 j=0029 a=0020
        string content = "BT /F2 11 Tf <00200010002E> Tj <0003> Tj <0021002000290020> Tj ET";
        string compressed = t.Combine("word.pdf");
        WritePdf(compressed, ("/Filter /FlateDecode", Zlib(cmap)), ("/Filter /FlateDecode", Zlib(content)));
        Assert.Contains("año baja", TextExtractor.Extract(compressed));
    }

    [Fact]
    public void ExtractsOfficeAndSubtitles()
    {
        using var t = new TempFolder();
        string docx = t.Combine("a.docx");
        using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
            w.Write("""<w:document xmlns:w="w"><w:body><w:p><w:r><w:t>Presu</w:t></w:r><w:r><w:t>puesto</w:t></w:r></w:p><w:p><w:r><w:t>de obra</w:t></w:r></w:p></w:body></w:document>""");
        string docText = TextExtractor.Extract(docx);
        Assert.Contains("Presupuesto", docText);                       // trozos de un párrafo se juntan
        Assert.Contains("de obra", docText);

        string pptx = t.Combine("b.pptx");
        using (var zip = ZipFile.Open(pptx, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("ppt/slides/slide1.xml").Open()))
            w.Write("""<p:sld xmlns:p="p" xmlns:a="a"><a:p><a:r><a:t>Ventas del trimestre</a:t></a:r></a:p></p:sld>""");
        Assert.Contains("Ventas del trimestre", TextExtractor.Extract(pptx));

        string srt = t.File("peli.srt", "1\n00:00:01,000 --> 00:00:02,000\n¿Dónde está el tesoro?\n");
        Assert.Contains("tesoro", TextExtractor.Extract(srt));
        Assert.Equal("", TextExtractor.Extract(t.File("roto.pdf", "no es un pdf")));
    }

    [Fact]
    public void IndexFindsDocumentsByWordsAndUpdatesIncrementally()
    {
        using var t = new TempFolder();
        using var store = new TempFolder();
        var a = t.File("notas.txt", "El contrato de alquiler vence en marzo.");
        var b = t.File("guion.srt", "1\n00:00:01,000 --> 00:00:02,000\nNos vemos en la playa en marzo\n");
        t.File("otro.txt", "nada que ver");

        var files = Directory.GetFiles(t.Path).Select(p => (p, new FileInfo(p).Length, new FileInfo(p).LastWriteTime)).ToList();
        var index = new ContentIndex();
        Assert.Equal(3, index.Update(files));
        Assert.Equal(0, index.Update(files));                           // nada cambió

        var fileIndex = FileIndex.Build(new[] { t.Path });
        string[] Find(string q) => fileIndex.Search(SearchQuery.Parse(q, providers: new SearchProviders { Content = index }))
            .Select(id => fileIndex.Get(id).Name).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "guion.srt", "notas.txt" }, Find("contenido:marzo"));
        Assert.Equal(new[] { "notas.txt" }, Find("contenido:\"alquiler marzo\""));   // todas las palabras
        Assert.Equal(new[] { "notas.txt" }, Find("contenido:alqui"));                // parte de una palabra
        Assert.Equal(new[] { "guion.srt" }, Find("contenido:marzo ext:srt"));
        Assert.Empty(Find("contenido:tesoro"));

        string saved = Path.Combine(store.Path, "texto.bin");
        index.Save(saved);
        var loaded = ContentIndex.Load(saved);
        Assert.Equal(3, loaded.Count);
        Assert.Single(loaded.FindPaths("playa"));

        File.Delete(a);
        File.WriteAllText(b, "otra cosa");
        File.SetLastWriteTime(b, DateTime.Now.AddMinutes(1));
        var now = Directory.GetFiles(t.Path).Select(p => (p, new FileInfo(p).Length, new FileInfo(p).LastWriteTime)).ToList();
        Assert.Equal(1, loaded.Update(now));                            // solo se relee el que cambió
        Assert.Empty(loaded.FindPaths("marzo"));
        Assert.Equal(2, loaded.Count);
    }
}

[Collection(TextExtractorCollection.Name)]
public class OcrHookTests
{
    [Fact]
    public void ScannedFilesUseTheOcrFallbackOnlyWhenThereIsNoText()
    {
        using var t = new TempFolder();
        var photo = t.File("ticket.jpg", "\xFF\xD8 binario");
        var scanned = t.File("escaneo.pdf", "%PDF-1.4\n1 0 obj << /Subtype /Image >> stream\nxxx\nendstream endobj\n%%EOF");
        var withText = t.File("notas.txt", "Factura de la tienda con bastante texto escrito.");
        var calls = new List<string>();
        try
        {
            Assert.Equal("", TextExtractor.Extract(photo));               // sin OCR: nada (y no lee basura binaria)
            Assert.False(TextExtractor.Supports(photo));

            TextExtractor.OcrFallback = path => { calls.Add(Path.GetFileName(path)); return "TOTAL 23,50 EUR Supermercado"; };
            Assert.True(TextExtractor.Supports(photo));
            Assert.Contains("Supermercado", TextExtractor.Extract(photo));
            Assert.Contains("Supermercado", TextExtractor.Extract(scanned));
            Assert.Contains("Factura", TextExtractor.Extract(withText));  // tiene texto: no hace falta OCR
            Assert.Equal(new[] { "ticket.jpg", "escaneo.pdf" }, calls);

            // Al activar el OCR se vuelven a leer los que habían quedado sin texto.
            TextExtractor.OcrFallback = null;
            var index = new ContentIndex();
            var files = new[] { photo, withText }.Select(p => (p, new FileInfo(p).Length, new FileInfo(p).LastWriteTime)).ToList();
            index.Update(files);
            Assert.Empty(index.FindPaths("supermercado"));
            TextExtractor.OcrFallback = _ => "ticket del supermercado";
            Assert.Equal(1, index.ForgetEmpty());
            Assert.Equal(1, index.Update(files));
            Assert.Single(index.FindPaths("supermercado"));
        }
        finally
        {
            TextExtractor.OcrFallback = null;
        }
    }
}
