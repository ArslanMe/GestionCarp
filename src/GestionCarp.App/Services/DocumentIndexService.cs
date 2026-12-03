using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using GestionCarp.Core.Content;
using GestionCarp.Core.Search;

namespace GestionCarp.App.Services;

/// <summary>
/// Mantiene el catálogo de documentos (título y autor de PDF, Word, EPUB…) a partir del índice de Buscar.
/// Trabaja en segundo plano y solo lee los documentos nuevos o modificados; el resultado se guarda en disco.
/// </summary>
public static class DocumentIndexService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "indices", "documentos.bin");

    private static readonly DispatcherTimer Debounce = new() { Interval = TimeSpan.FromSeconds(20) };
    private static readonly string ContentPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "indices", "contenido.bin");

    private static DocumentCatalog _catalog = new();
    private static ContentIndex _content = new();
    private static bool _started;
    private static bool _running;
    private static bool _again;

    static DocumentIndexService()
    {
        Debounce.Tick += (_, _) => { Debounce.Stop(); _ = UpdateAsync(); };
    }

    public static DocumentCatalog Catalog => _catalog;

    /// <summary>Palabras del contenido de los documentos («contenido:»).</summary>
    public static ContentIndex Content => _content;

    /// <summary>Qué se está leyendo: títulos o el texto de dentro.</summary>
    public static bool ReadingContent { get; private set; }

    /// <summary>Buscar dentro del texto de los documentos (se puede desactivar: la primera lectura lleva un rato).</summary>
    public static bool ContentEnabled => App.Settings.SearchContent;

    /// <summary>Leer también imágenes y PDF escaneados con el OCR de Windows (más lento; se activa a mano).</summary>
    public static bool OcrEnabled => App.Settings.SearchOcr && OcrService.IsAvailable;

    /// <summary>Activa o desactiva el OCR. Al activarlo se vuelven a leer los documentos que no tenían texto.</summary>
    public static async Task<bool> SetOcrEnabledAsync(bool enabled)
    {
        if (enabled && !OcrService.IsAvailable) return false;
        App.Settings.SearchOcr = enabled;
        App.Settings.Save();
        TextExtractor.OcrFallback = enabled ? OcrService.Recognize : null;
        if (enabled && ContentEnabled)
        {
            _content.ForgetEmpty();
            await UpdateAsync();
        }
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    public static bool IsUpdating => _running;

    /// <summary>Progreso de la lectura de documentos (leídos, total).</summary>
    public static (int Done, int Total) Progress { get; private set; }

    public static event EventHandler? Changed;

    /// <summary>Al abrir la pestaña Buscar: carga el catálogo guardado y lo actualiza cuando el índice esté listo.</summary>
    public static async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        if (OcrEnabled) TextExtractor.OcrFallback = OcrService.Recognize;
        _catalog = await Task.Run(() => DocumentCatalog.Load(FilePath));
        if (ContentEnabled) _content = await Task.Run(() => ContentIndex.Load(ContentPath));
        Changed?.Invoke(null, EventArgs.Empty);
        SearchIndexService.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Mientras se crea el índice se espera; los cambios sueltos se agrupan.
            if (!SearchIndexService.IsBuilding) { Debounce.Stop(); Debounce.Start(); }
        });
        if (SearchIndexService.Index is not null && !SearchIndexService.IsBuilding) await UpdateAsync();
    }

    /// <summary>Activar o desactivar la búsqueda en el contenido (al desactivarla se borra el índice para no ocupar).</summary>
    public static async Task SetContentEnabledAsync(bool enabled)
    {
        App.Settings.SearchContent = enabled;
        App.Settings.Save();
        if (enabled)
        {
            _content = await Task.Run(() => ContentIndex.Load(ContentPath));
            await UpdateAsync();
        }
        else
        {
            _content = new ContentIndex();
            try { File.Delete(ContentPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    private static async Task UpdateAsync()
    {
        if (_running) { _again = true; return; }
        var index = SearchIndexService.Index;
        if (index is null) return;
        _running = true;
        Changed?.Invoke(null, EventArgs.Empty);
        try
        {
            var catalog = _catalog;
            // El progreso se muestra como mucho 4 veces por segundo (no una vez por documento).
            var shown = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                Progress = p;
                if (p.Done < p.Total && shown.ElapsedMilliseconds < 250) return;
                shown.Restart();
                Changed?.Invoke(null, EventArgs.Empty);
            });
            int read = await Task.Run(() =>
            {
                string extensions = string.Join(";", DocumentCatalog.Extensions.Select(e => e.TrimStart('.')));
                var ids = index.Search(SearchQuery.Parse("ext:" + extensions + " file:"));
                var docs = ids.Select(id => index.Get(id)).Select(e => (e.FullPath, e.Size, e.Modified)).ToList();
                return catalog.Update(docs, progress, CancellationToken.None);
            });
            if (read > 0) await Task.Run(() => { try { catalog.Save(FilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { } });

            // Después, el texto de dentro (más lento: se lee todo el documento).
            if (ContentEnabled)
            {
                ReadingContent = true;
                var content = _content;
                int changed = await Task.Run(() =>
                {
                    string extensions = string.Join(";", TextExtractor.Extensions.Select(e => e.TrimStart('.')));
                    var ids = index.Search(SearchQuery.Parse("ext:" + extensions + " file: size:<100mb"));
                    var files = ids.Select(id => index.Get(id)).Select(e => (e.FullPath, e.Size, e.Modified)).ToList();
                    if (OcrEnabled)
                    {
                        // Imágenes con OCR: solo las de un tamaño razonable (ni iconos ni fotos enormes de cámara RAW).
                        string images = string.Join(";", TextExtractor.ImageExtensions.Select(e => e.TrimStart('.')));
                        files.AddRange(index.Search(SearchQuery.Parse("ext:" + images + " file: size:20kb..25mb"))
                            .Select(id => index.Get(id)).Select(e => (e.FullPath, e.Size, e.Modified)));
                    }
                    return content.Update(files, progress, CancellationToken.None);
                });
                if (changed > 0) await Task.Run(() => { try { content.Save(ContentPath); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
            }
        }
        finally
        {
            _running = false;
            ReadingContent = false;
            Progress = default;
            Changed?.Invoke(null, EventArgs.Empty);
        }
        if (_again) { _again = false; await UpdateAsync(); }
    }
}
