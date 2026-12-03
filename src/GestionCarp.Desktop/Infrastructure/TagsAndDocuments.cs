using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GestionCarp.Core.Content;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;
using GestionCarp.Core.Tags;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>Etiquetas de colores (las mismas 7 que en Windows): almacén, colores y el menú «🏷 Etiquetas».</summary>
public static class Tags
{
    public static TagStore Store { get; } = new(Path.Combine(DesktopSettings.Folder, "etiquetas.json"));

    private static readonly Dictionary<string, IBrush> Cache = new();

    public static IBrush BrushFor(string id)
    {
        if (!Cache.TryGetValue(id, out var brush))
            Cache[id] = brush = new SolidColorBrush(Color.Parse(Store.Definition(id)?.Color ?? "#94A3B8")).ToImmutable();
        return brush;
    }

    public static IReadOnlyList<IBrush> BrushesFor(string path) => Store.Get(path).Select(BrushFor).ToList();

    /// <summary>Submenú para unos elementos: marcar/desmarcar cada color, quitar todas y cambiar nombres.</summary>
    public static MenuItem BuildMenu(IReadOnlyCollection<string> paths)
    {
        var root = new MenuItem { Header = L.T("tags_menu") };
        foreach (var tag in Store.Definitions)
        {
            string id = tag.Id;
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = BrushFor(id), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock { Text = tag.DisplayName, VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem
            {
                Header = header,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = paths.Count > 0 && paths.All(p => Store.Has(p, id)),
                IsEnabled = paths.Count > 0,
            };
            item.Click += (_, _) => Store.Toggle(paths, id);
            root.Items.Add(item);
        }
        root.Items.Add(new Separator());
        var clear = new MenuItem { Header = L.T("tags_clear"), IsEnabled = paths.Any(p => Store.Get(p).Count > 0) };
        clear.Click += (_, _) => Store.Clear(paths);
        root.Items.Add(clear);
        var rename = new MenuItem { Header = L.T("tags_rename") };
        rename.Click += async (_, _) =>
        {
            foreach (var tag in Store.Definitions)
            {
                var name = await Dialogs.PromptAsync(L.T("tags_rename_title"), L.T("tags_rename_help"), tag.DisplayName);
                if (name is null) return;
                Store.Rename(tag.Id, name.Trim() == new TagDefinition { Id = tag.Id }.DisplayName ? null : name);
            }
        };
        root.Items.Add(rename);
        return root;
    }
}

/// <summary>
/// Catálogo de documentos (título y autor) e índice del texto de dentro, para «doc:», «titulo:», «autor:» y
/// «contenido:». Se actualiza en segundo plano a partir del índice de Buscar y se guarda en disco.
/// </summary>
public static class Documents
{
    private static readonly string CatalogPath = Path.Combine(DesktopSettings.Folder, "indices", "documentos.bin");
    private static readonly string ContentPath = Path.Combine(DesktopSettings.Folder, "indices", "contenido.bin");
    private static bool _started, _running, _again;
    // Los cambios en disco se agrupan: los documentos se repasan como mucho cada 20 segundos.
    private static readonly DispatcherTimer Debounce = new() { Interval = TimeSpan.FromSeconds(20) };

    public static DocumentCatalog Catalog { get; private set; } = new();
    public static ContentIndex Content { get; private set; } = new();
    public static (int Done, int Total) Progress { get; private set; }
    public static bool IsUpdating => _running;
    public static event Action? Changed;

    public static bool OcrEnabled => App.Settings.SearchOcr && OcrService.IsAvailable;

    public static SearchProviders Providers => new() { Documents = Catalog, Content = Content, Tags = Tags.Store };

    public static async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        if (OcrEnabled) TextExtractor.OcrFallback = OcrService.Recognize;
        Catalog = await Task.Run(() => DocumentCatalog.Load(CatalogPath));
        if (App.Settings.SearchContent) Content = await Task.Run(() => ContentIndex.Load(ContentPath));
        Debounce.Tick += (_, _) => { Debounce.Stop(); _ = UpdateAsync(); };
        ViewModels.DesktopIndex.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (!ViewModels.DesktopIndex.IsBuilding) { Debounce.Stop(); Debounce.Start(); }
        });
        if (!ViewModels.DesktopIndex.IsBuilding) await UpdateAsync();
    }

    public static async Task SetContentAsync(bool enabled)
    {
        App.Settings.SearchContent = enabled;
        App.Settings.Save();
        if (enabled) { Content = await Task.Run(() => ContentIndex.Load(ContentPath)); await UpdateAsync(); }
        else { Content = new ContentIndex(); try { File.Delete(ContentPath); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        Changed?.Invoke();
    }

    public static async Task SetOcrAsync(bool enabled)
    {
        App.Settings.SearchOcr = enabled;
        App.Settings.Save();
        TextExtractor.OcrFallback = OcrEnabled ? OcrService.Recognize : null;
        if (OcrEnabled) { Content.ForgetEmpty(); await UpdateAsync(); }
        Changed?.Invoke();
    }

    private static async Task UpdateAsync()
    {
        var index = ViewModels.DesktopIndex.Index;
        if (index is null) return;
        if (_running) { _again = true; return; }
        _running = true;
        Changed?.Invoke();
        try
        {
            // El progreso se muestra como mucho 4 veces por segundo (no una vez por documento).
            var shown = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                Progress = p;
                if (p.Done < p.Total && shown.ElapsedMilliseconds < 250) return;
                shown.Restart();
                Changed?.Invoke();
            });
            var catalog = Catalog;
            if (await Task.Run(() => catalog.Update(Find(index, DocumentCatalog.Extensions, ""), progress, CancellationToken.None)) > 0)
                await Task.Run(() => Save(() => catalog.Save(CatalogPath)));
            if (App.Settings.SearchContent)
            {
                var content = Content;
                bool ocr = OcrEnabled;
                int read = await Task.Run(() =>
                {
                    var files = Find(index, TextExtractor.Extensions, " size:<100mb");
                    if (ocr) files.AddRange(Find(index, TextExtractor.ImageExtensions, " size:20kb..25mb"));
                    return content.Update(files, progress, CancellationToken.None);
                });
                if (read > 0) await Task.Run(() => Save(() => content.Save(ContentPath)));
            }
        }
        finally
        {
            _running = false;
            Progress = default;
            Changed?.Invoke();
        }
        if (_again) { _again = false; await UpdateAsync(); }
    }

    private static List<(string, long, DateTime)> Find(FileIndex index, IReadOnlySet<string> extensions, string extra)
    {
        var ids = index.Search(SearchQuery.Parse("ext:" + string.Join(";", extensions.Select(e => e.TrimStart('.'))) + " file:" + extra));
        return ids.Select(id => index.Get(id)).Select(e => (e.FullPath, e.Size, e.Modified)).ToList();
    }

    private static void Save(Action save)
    {
        try { save(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
