using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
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
    private static DocumentCatalog _catalog = new();
    private static bool _started;
    private static bool _running;
    private static bool _again;

    static DocumentIndexService()
    {
        Debounce.Tick += (_, _) => { Debounce.Stop(); _ = UpdateAsync(); };
    }

    public static DocumentCatalog Catalog => _catalog;

    public static bool IsUpdating => _running;

    /// <summary>Progreso de la lectura de documentos (leídos, total).</summary>
    public static (int Done, int Total) Progress { get; private set; }

    public static event EventHandler? Changed;

    /// <summary>Al abrir la pestaña Buscar: carga el catálogo guardado y lo actualiza cuando el índice esté listo.</summary>
    public static async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        _catalog = await Task.Run(() => DocumentCatalog.Load(FilePath));
        Changed?.Invoke(null, EventArgs.Empty);
        SearchIndexService.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Mientras se crea el índice se espera; los cambios sueltos se agrupan.
            if (!SearchIndexService.IsBuilding) { Debounce.Stop(); Debounce.Start(); }
        });
        if (SearchIndexService.Index is not null && !SearchIndexService.IsBuilding) await UpdateAsync();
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
            var progress = new Progress<(int Done, int Total)>(p => { Progress = p; Changed?.Invoke(null, EventArgs.Empty); });
            int read = await Task.Run(() =>
            {
                string extensions = string.Join(";", DocumentCatalog.Extensions.Select(e => e.TrimStart('.')));
                var ids = index.Search(SearchQuery.Parse("ext:" + extensions + " file:"));
                var docs = ids.Select(id => index.Get(id)).Select(e => (e.FullPath, e.Size, e.Modified)).ToList();
                return catalog.Update(docs, progress, CancellationToken.None);
            });
            if (read > 0) await Task.Run(() => { try { catalog.Save(FilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        }
        finally
        {
            _running = false;
            Progress = default;
            Changed?.Invoke(null, EventArgs.Empty);
        }
        if (_again) { _again = false; await UpdateAsync(); }
    }
}
