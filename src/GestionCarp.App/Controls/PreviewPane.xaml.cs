using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GestionCarp.App.Services;
using GestionCarp.Core.Preview;

namespace GestionCarp.App.Controls;

/// <summary>
/// Vista previa de un archivo o carpeta: imagen, miniatura de Windows (vídeo, música, PDF…), texto o
/// subtítulos, y una ficha con tamaño, fechas, resolución, duración, cámara, artista…
/// </summary>
public partial class PreviewPane : UserControl
{
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(PreviewPane), new PropertyMetadata(null, (d, _) => ((PreviewPane)d).Schedule()));

    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private CancellationTokenSource? _cts;
    private string? _shown;

    public PreviewPane()
    {
        InitializeComponent();
        _delay.Tick += (_, _) => { _delay.Stop(); _ = LoadAsync(FilePath); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Schedule(); };
    }

    /// <summary>Ruta del archivo o carpeta que se muestra.</summary>
    public string? FilePath { get => (string?)GetValue(FilePathProperty); set => SetValue(FilePathProperty, value); }

    /// <summary>Se espera un momento: al recorrer la lista con las flechas solo se carga donde uno se para.</summary>
    private void Schedule()
    {
        if (!IsVisible) return;
        _delay.Stop();
        _delay.Start();
    }

    private async Task LoadAsync(string? path)
    {
        if (path == _shown) return;
        _shown = path;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var token = cts.Token;

        var kind = FilePreview.Detect(path);
        if (kind == PreviewKind.None || path is null)
        {
            Body.Visibility = Visibility.Collapsed;
            Empty.Visibility = Visibility.Visible;
            Picture.Source = null;
            return;
        }

        Empty.Visibility = Visibility.Collapsed;
        Body.Visibility = Visibility.Visible;
        NameText.Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;
        NameText.ToolTip = path;
        Icon.Text = IconFor(kind);
        // «Leer texto»: fotos de documentos, capturas y PDF (si son escaneados, con el OCR de Windows).
        ReadTextButton.Visibility = kind == PreviewKind.Image || path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        Picture.Source = null;
        TextView.Text = "";
        TextView.Visibility = Visibility.Collapsed;
        BigIcon.Visibility = Visibility.Collapsed;
        Loading.Visibility = Visibility.Visible;
        DetailsList.ItemsSource = null;

        try
        {
            var details = Task.Run(() => FilePreview.Details(path), token);
            if (kind == PreviewKind.Text)
            {
                string text = await Task.Run(() => FilePreview.ReadText(path), token);
                if (token.IsCancellationRequested) return;
                TextView.Text = text;
                TextView.Visibility = Visibility.Visible;
            }
            else
            {
                BitmapSource? image = null;
                if (kind == PreviewKind.Image && FilePreview.DirectImageExtensions.Contains(Path.GetExtension(path)))
                    image = await Task.Run(() => LoadImage(path, 900), token);
                image ??= await ShellThumbnail.GetAsync(path, 512, token);
                if (token.IsCancellationRequested) return;
                if (image is not null) Picture.Source = image;
                else
                {
                    BigIcon.Text = IconFor(kind);
                    BigIcon.Visibility = Visibility.Visible;
                }
            }
            var list = await details;
            if (token.IsCancellationRequested) return;
            DetailsList.ItemsSource = list;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            TextView.Text = ex.Message;
            TextView.Visibility = Visibility.Visible;
        }
        finally
        {
            if (!token.IsCancellationRequested) Loading.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Carga la imagen reducida (no la entera), respetando la orientación EXIF si la tiene.</summary>
    private static BitmapSource? LoadImage(string path, int width)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = width;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return Rotate(image, path);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                   or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            return null;
        }
    }

    private static BitmapSource Rotate(BitmapSource image, string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort orientation)
            {
                double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
                if (angle != 0)
                {
                    var rotated = new TransformedBitmap(image, new System.Windows.Media.RotateTransform(angle));
                    rotated.Freeze();
                    return rotated;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or ArgumentException
                                   or System.Runtime.InteropServices.COMException or FileFormatException)
        {
        }
        return image;
    }

    private static string IconFor(PreviewKind kind) => kind switch
    {
        PreviewKind.Folder => "📁",
        PreviewKind.Image => "🖼",
        PreviewKind.Video => "🎬",
        PreviewKind.Audio => "🎵",
        PreviewKind.Text => "📄",
        _ => "📎",
    };

    /// <summary>Saca el texto (el que trae el PDF o, si no tiene, por OCR) y lo muestra para leerlo o copiarlo.</summary>
    private async void OnReadText(object sender, RoutedEventArgs e)
    {
        if (FilePath is not { } path) return;
        string shownPath = path;
        ReadTextButton.IsEnabled = false;
        Loading.Visibility = Visibility.Visible;
        try
        {
            string text = await Task.Run(() => GestionCarp.Core.Content.TextExtractor.ExtractWithoutOcr(path));
            if (text.Trim().Length < 20)
            {
                if (!OcrService.IsAvailable)
                {
                    Dialogs.Info(GestionCarp.Core.Localization.L.T("ocr_unavailable"));
                    return;
                }
                text = await Task.Run(() => OcrService.RecognizeAsync(path));
            }
            if (_shown != shownPath) return; // se eligió otro archivo mientras tanto
            Picture.Source = null;
            BigIcon.Visibility = Visibility.Collapsed;
            TextView.Text = text.Trim().Length > 0 ? text.Trim() : GestionCarp.Core.Localization.L.T("ocr_no_text");
            TextView.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
        finally
        {
            ReadTextButton.IsEnabled = true;
            Loading.Visibility = Visibility.Collapsed;
        }
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (FilePath is null) return;
        try { Process.Start(new ProcessStartInfo(FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private void OnOpenLocation(object sender, RoutedEventArgs e)
    {
        if (FilePath is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{FilePath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}
