using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GestionCarp.App.Services;

/// <summary>
/// Reconocimiento de texto (OCR) con el motor que trae Windows 10/11, sin instalar nada más: lee fotos de
/// documentos, capturas y PDF escaneados (renderizando sus páginas con el lector de PDF de Windows).
/// Usa los idiomas instalados en Windows.
/// </summary>
public static class OcrService
{
    /// <summary>Páginas de un PDF escaneado que se leen como máximo (la primera parte suele bastar para buscar).</summary>
    public const int MaxPdfPages = 15;

    private static OcrEngine? _engine;
    private static bool _checked;

    private static OcrEngine? Engine
    {
        get
        {
            if (_checked) return _engine;
            _checked = true;
            try { _engine = OcrEngine.TryCreateFromUserProfileLanguages(); }
            catch (Exception) { _engine = null; }
            return _engine;
        }
    }

    /// <summary>Windows tiene el reconocimiento de texto para alguno de los idiomas del usuario.</summary>
    public static bool IsAvailable => Engine is not null;

    /// <summary>Idioma con el que se reconoce («Español (España)»).</summary>
    public static string Language => Engine?.RecognizerLanguage.DisplayName ?? "";

    /// <summary>Versión para hilos de fondo (el índice de contenido).</summary>
    public static string Recognize(string path) => RecognizeAsync(path).GetAwaiter().GetResult();

    public static async Task<string> RecognizeAsync(string path)
    {
        var engine = Engine;
        if (engine is null) return "";
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var pdf = await PdfDocument.LoadFromFileAsync(file);
            var sb = new StringBuilder();
            for (uint i = 0; i < Math.Min(pdf.PageCount, (uint)MaxPdfPages); i++)
            {
                using var page = pdf.GetPage(i);
                using var stream = new InMemoryRandomAccessStream();
                // A unos 200 ppp para que el texto pequeño se lea bien (sin pasar del máximo del motor).
                double width = Math.Min(page.Size.Width * 200 / 72, OcrEngine.MaxImageDimension);
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = (uint)width });
                sb.AppendLine(await RecognizeStreamAsync(engine, stream));
            }
            return sb.ToString();
        }
        using (var stream = await file.OpenAsync(FileAccessMode.Read))
            return await RecognizeStreamAsync(engine, stream);
    }

    private static async Task<string> RecognizeStreamAsync(OcrEngine engine, IRandomAccessStream stream)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        uint max = OcrEngine.MaxImageDimension;
        var transform = new BitmapTransform();
        if (decoder.PixelWidth > max || decoder.PixelHeight > max)
        {
            double scale = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
            transform.ScaledWidth = (uint)(decoder.PixelWidth * scale);
            transform.ScaledHeight = (uint)(decoder.PixelHeight * scale);
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join("\n", result.Lines.Select(l => l.Text));
    }
}
