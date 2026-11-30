using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GestionCarp.Core.Content;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Preview;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.Controls;

/// <summary>Vista previa: imagen, miniatura (vídeo, música, PDF), texto o subtítulos, y la ficha del archivo.</summary>
public partial class PreviewPane : UserControl
{
    public static readonly StyledProperty<string?> FilePathProperty = AvaloniaProperty.Register<PreviewPane, string?>(nameof(FilePath));

    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private CancellationTokenSource? _cts;
    private string? _shown;

    public PreviewPane()
    {
        InitializeComponent();
        _delay.Tick += (_, _) => { _delay.Stop(); _ = LoadAsync(FilePath); };
        this.GetObservable(FilePathProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<string?>(_ => { _delay.Stop(); _delay.Start(); }));
    }

    public string? FilePath { get => GetValue(FilePathProperty); set => SetValue(FilePathProperty, value); }

    private async Task LoadAsync(string? path)
    {
        if (path == _shown) return;
        _shown = path;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var kind = FilePreview.Detect(path);
        if (path is null || kind == PreviewKind.None)
        {
            Body.IsVisible = false;
            Empty.IsVisible = true;
            return;
        }
        Empty.IsVisible = false;
        Body.IsVisible = true;
        NameText.Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        IconText.Text = Icon(kind);
        ReadTextButton.IsVisible = kind == PreviewKind.Image || path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        Picture.Source = null;
        TextView.IsVisible = false;
        BigIcon.IsVisible = false;
        Loading.IsVisible = true;
        DetailsList.ItemsSource = null;
        try
        {
            var details = Task.Run(() => FilePreview.Details(path));
            if (kind == PreviewKind.Text)
            {
                string text = await Task.Run(() => FilePreview.ReadText(path));
                if (cts.IsCancellationRequested) return;
                TextView.Text = text;
                TextView.IsVisible = true;
            }
            else
            {
                var bitmap = await Task.Run(() => LoadPicture(path, kind));
                if (cts.IsCancellationRequested) return;
                if (bitmap is not null) Picture.Source = bitmap;
                else { BigIcon.Text = Icon(kind); BigIcon.IsVisible = true; }
            }
            var list = await details;
            if (!cts.IsCancellationRequested) DetailsList.ItemsSource = list;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TextView.Text = ex.Message;
            TextView.IsVisible = true;
        }
        finally
        {
            if (!cts.IsCancellationRequested) Loading.IsVisible = false;
        }
    }

    private static Bitmap? LoadPicture(string path, PreviewKind kind)
    {
        try
        {
            if (kind == PreviewKind.Image)
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, 900);
            }
            if (Thumbnailer.Get(path) is { } thumb)
            {
                using var stream = File.OpenRead(thumb);
                return new Bitmap(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException) { }
        catch (Exception) { /* formatos que el decodificador no entiende */ }
        return kind == PreviewKind.Folder ? null : null;
    }

    private static string Icon(PreviewKind kind) => kind switch
    {
        PreviewKind.Folder => "📁",
        PreviewKind.Image => "🖼",
        PreviewKind.Video => "🎬",
        PreviewKind.Audio => "🎵",
        PreviewKind.Text => "📄",
        _ => "📎",
    };

    /// <summary>El texto del PDF o, si es escaneado o una imagen, con OCR (Tesseract).</summary>
    private async void OnReadText(object? sender, RoutedEventArgs e)
    {
        if (FilePath is not { } path) return;
        string shown = path;
        Loading.IsVisible = true;
        try
        {
            string text = await Task.Run(() => TextExtractor.ExtractWithoutOcr(path));
            if (text.Trim().Length < 20)
            {
                if (!OcrService.IsAvailable) { await Dialogs.InfoAsync(L.T("docr_unavailable")); return; }
                text = await Task.Run(() => OcrService.Recognize(path));
            }
            if (_shown != shown) return;
            Picture.Source = null;
            BigIcon.IsVisible = false;
            TextView.Text = text.Trim().Length > 0 ? text.Trim() : L.T("ocr_no_text");
            TextView.IsVisible = true;
        }
        finally { Loading.IsVisible = false; }
    }

    private void OnOpen(object? sender, RoutedEventArgs e) { if (FilePath is { } p) Platform.Open(p); }
    private void OnShow(object? sender, RoutedEventArgs e) { if (FilePath is { } p) Platform.ShowInFolder(p); }
}
