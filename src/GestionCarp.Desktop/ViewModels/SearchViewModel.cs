using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>
/// Índice de búsqueda de la versión multiplataforma: la carpeta personal y los discos montados (memorias USB,
/// discos externos). Se guarda en disco y se mantiene al día con los avisos del sistema.
/// </summary>
public static class DesktopIndex
{
    private static readonly string CachePath = Path.Combine(DesktopSettings.Folder, "indices", "escritorio.bin");
    private static IndexWatcher? _watcher;
    private static bool _building;

    public static FileIndex? Index { get; private set; }
    public static bool IsBuilding => _building;
    public static int Progress { get; private set; }
    public static event Action? Changed;

    /// <summary>Qué se indexa: la carpeta personal y lo que esté montado en /media, /run/media o /mnt (en Windows, la carpeta del usuario).</summary>
    public static List<string> Roots()
    {
        var roots = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        if (!OperatingSystem.IsWindows())
        {
            string user = Environment.UserName;
            foreach (var mountBase in new[] { $"/media/{user}", $"/run/media/{user}", "/mnt" })
            {
                try { if (Directory.Exists(mountBase)) roots.AddRange(Directory.GetDirectories(mountBase)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return roots.Where(Directory.Exists).Distinct().ToList();
    }

    /// <summary>Lo que no interesa buscar (cachés, papelera, dependencias de programación…).</summary>
    public static List<string> Excludes()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new List<string>
        {
            Path.Combine(home, ".cache"), Path.Combine(home, ".local", "share", "Trash"), Path.Combine(home, ".var"),
            Path.Combine(home, "snap"), Path.Combine(home, ".nuget"), Path.Combine(home, ".dotnet"), Path.Combine(home, ".mozilla"),
            Path.Combine(home, ".config", "google-chrome"), Path.Combine(home, ".steam"),
            "node_modules", ".git", "__pycache__", ".venv", "AppData",
        };
    }

    public static async Task StartAsync()
    {
        if (Index is not null || _building) return;
        var cached = await Task.Run(() => FileIndex.Load(CachePath));
        if (cached is not null)
        {
            await UseAsync(cached);
            // Al abrir solo se repasan las carpetas que cambiaron; el recorrido completo, cada pocos días
            // (o si cambiaron los discos montados).
            bool sameRoots = cached.Roots.ToHashSet().SetEquals(Roots());
            if (sameRoots && DateTime.Now - cached.LastFullScan < FullScanEvery) _ = RefreshAsync(cached);
            else _ = RebuildAsync();
        }
        else
        {
            await RebuildAsync();
        }
    }

    /// <summary>Cada cuánto se recorre todo (para ver los archivos editados por dentro con la app cerrada).</summary>
    public static readonly TimeSpan FullScanEvery = TimeSpan.FromDays(3);

    /// <summary>Repaso rápido: solo las carpetas que cambiaron desde la última vez.</summary>
    private static async Task RefreshAsync(FileIndex index)
    {
        if (_building) return;
        _building = true;
        Changed?.Invoke();
        try
        {
            var progress = new Progress<IndexProgress>(p => { Progress = p.Items; Changed?.Invoke(); });
            var result = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                return index.Refresh(Excludes(), includeHidden: false, progress);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (result.HasChanges)
                await Task.Run(() => { try { index.Save(CachePath); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            _building = false;
            Changed?.Invoke();
        }
    }

    public static async Task RebuildAsync()
    {
        if (_building) return;
        _building = true;
        Changed?.Invoke();
        try
        {
            var progress = new Progress<IndexProgress>(p => { Progress = p.Items; Changed?.Invoke(); });
            var index = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; // que no entorpezca el uso del equipo
                return FileIndex.Build(Roots(), Excludes(), includeHidden: false, ignoreAccents: true, progress);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await UseAsync(index);
            await Task.Run(() => { try { index.Save(CachePath); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        }
        finally
        {
            _building = false;
            Changed?.Invoke();
        }
    }

    private static async Task UseAsync(FileIndex index)
    {
        _watcher?.Dispose();
        _watcher = null;
        Index = index;
        Changed?.Invoke();
        // En Linux, vigilar toda la carpeta personal recorre cada subcarpeta: se hace fuera de la ventana.
        // Si son demasiadas para el límite del sistema, no se vigilan (dejaría sin avisos a otros programas).
        var (watcher, limited) = await Task.Run(() =>
        {
            if (!IndexWatcher.FitsWatchLimit(index.FolderCount)) return ((IndexWatcher?)null, true);
            try { return (new IndexWatcher(index, Excludes(), skipHidden: true), false); }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException) { return (null, false); }
        });
        if (!ReferenceEquals(Index, index)) { watcher?.Dispose(); return; }
        if (watcher is not null)
        {
            _watcher = watcher;
            watcher.Changed += (_, _) => Dispatcher.UIThread.Post(() => Changed?.Invoke());
            watcher.Overflowed += (_, _) => Dispatcher.UIThread.Post(QuickRefresh);
            watcher.LimitReached += (_, _) => Dispatcher.UIThread.Post(() => SetLimited(true));
            limited |= watcher.IsLimited;
        }
        SetLimited(limited);
    }

    /// <summary>Linux no deja vigilar todas las carpetas: el índice se repasa cada 10 minutos.</summary>
    public static bool IsLimited { get; private set; }

    private static DispatcherTimer? _periodic;
    private static DateTime _lastQuick;

    private static void SetLimited(bool limited)
    {
        IsLimited = limited;
        if (limited)
        {
            if (_periodic is null)
            {
                _periodic = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
                _periodic.Tick += (_, _) => QuickRefresh();
            }
            _periodic.Start();
        }
        else _periodic?.Stop();
        Changed?.Invoke();
    }

    /// <summary>Repaso rápido (como mucho uno por minuto): si se perdieron avisos o no se puede vigilar.</summary>
    private static void QuickRefresh()
    {
        if (Index is not { } index || _building || DateTime.Now - _lastQuick < TimeSpan.FromMinutes(1)) return;
        _lastQuick = DateTime.Now;
        _ = RefreshAsync(index);
    }
}

/// <summary>Una fila de resultados (se crea solo cuando se muestra).</summary>
public sealed class ResultRow
{
    public ResultRow(IndexEntry entry) => Entry = entry;

    public IndexEntry Entry { get; }
    public string Name => Entry.Name;
    public string Folder => Entry.Folder;
    public string FullPath => Entry.FullPath;
    public string SizeText => Entry.IsDirectory ? "" : SizeFormatter.Format(Entry.Size);
    public string ModifiedText => Entry.Modified == DateTime.MinValue ? "" : Entry.Modified.ToString("g", CultureInfo.CurrentCulture);
    public IReadOnlyList<Avalonia.Media.IBrush> TagBrushes => Tags.BrushesFor(Entry.FullPath);
    public string DocumentText => Documents.Catalog.Get(Entry.FullPath) is { } d ? (d.Title.Length > 0 && d.Author.Length > 0 ? d.Title + " · " + d.Author : d.Title + d.Author) : "";
    public string Icon => Entry.IsDirectory ? "📁" : MediaFiles.Categorize(Entry.Name) switch
    {
        FileCategory.Video => "🎬",
        FileCategory.Audio => "🎵",
        FileCategory.Image => "🖼",
        FileCategory.Subtitle => "💬",
        FileCategory.Archive => "📦",
        FileCategory.Program => "⚙",
        _ => "📄",
    };
}

/// <summary>Lista virtual: guarda solo los ids y crea las filas al mostrarlas (cientos de miles sin esperar).</summary>
public sealed class ResultList : IList, IReadOnlyList<ResultRow>, INotifyCollectionChanged
{
    public static readonly ResultList Empty = new(null, Array.Empty<int>());
    private readonly FileIndex? _index;
    private readonly int[] _ids;
    private readonly Dictionary<int, ResultRow> _cache = new();

    public ResultList(FileIndex? index, int[] ids)
    {
        _index = index;
        _ids = ids;
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged { add { } remove { } }
    public int Count => _ids.Length;

    public ResultRow this[int position]
    {
        get
        {
            if (!_cache.TryGetValue(position, out var row))
            {
                if (_cache.Count > 4000) _cache.Clear();
                row = new ResultRow(_index!.Get(_ids[position]));
                _cache[position] = row;
            }
            return row;
        }
    }

    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    public IEnumerator<ResultRow> GetEnumerator() { for (int i = 0; i < _ids.Length; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public int IndexOf(object? value)
    {
        if (value is not ResultRow row) return -1;
        foreach (var (position, cached) in _cache) if (ReferenceEquals(cached, row)) return position;
        return Array.IndexOf(_ids, row.Entry.Id);
    }
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) { for (int i = 0; i < _ids.Length; i++) array.SetValue(this[i], index + i); }
}

/// <summary>Pestaña «Buscar»: resultados instantáneos al escribir, con la sintaxis de Everything.</summary>
public sealed class SearchViewModel : ObservableObject
{
    private string _query = "";
    private bool _matchPath;
    private ResultList _results = ResultList.Empty;
    private ResultRow? _selected;
    private string _resultText = "";
    private string _indexText = "";
    private CancellationTokenSource? _cts;
    private bool _wasBuilding;
    private SearchSort _sort = SearchSort.Name;
    private bool _descending;
    private string _lastQuery = "";
    private int[] _lastIds = Array.Empty<int>();
    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(800) };

    public SearchViewModel()
    {
        Documents.Changed += () => Dispatcher.UIThread.Post(UpdateIndexText);
        Tags.Store.Changed += (_, _) => Dispatcher.UIThread.Post(() => { _lastIds = Array.Empty<int>(); Run(false); });
        DesktopIndex.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            UpdateIndexText();
            _refresh.Stop();
            _refresh.Start();
        });
        _refresh.Tick += (_, _) => { _refresh.Stop(); _lastIds = Array.Empty<int>(); Run(false); };
        _historyTimer.Tick += (_, _) => { _historyTimer.Stop(); Remember(); };
        OpenCommand = new RelayCommand(() => { if (Selected is { } r) Open(r); }, () => Selected is not null);
        OpenFolderCommand = new RelayCommand(() => { if (Selected is { } r) ShowInFolder(r); }, () => Selected is not null);
        CopyPathCommand = new RelayCommand(async () => { if (Selected is { } r) await Dialogs.CopyTextAsync(r.FullPath); }, () => Selected is not null);
        ReindexCommand = new RelayCommand(() => _ = DesktopIndex.RebuildAsync(), () => !DesktopIndex.IsBuilding);
        ClearCommand = new RelayCommand(() => Query = "");
        SaveFavoriteCommand = new RelayCommand(async () =>
        {
            var name = await Dialogs.PromptAsync(L.T("fav_save_title"), L.F("fav_save_prompt", Query.Trim()), Query.Trim());
            if (string.IsNullOrWhiteSpace(name)) return;
            App.Settings.SearchFavorites = SavedSearches.SaveFavorite(Favorites, new FavoriteSearch { Name = name.Trim(), Query = Query.Trim(), MatchPath = MatchPath });
            App.Settings.Save();
            OnPropertyChanged(nameof(Favorites));
        }, () => Query.Trim().Length > 0);
        SortCommand = new RelayCommand(p => { if (p is string s && Enum.TryParse<SearchSort>(s, out var sort)) SortBy(sort); });
        ApplyCommand = new RelayCommand(p =>
        {
            if (p is FavoriteSearch f) Apply(f.Query, f.MatchPath);
            else if (p is string q) Apply(q);
        });
        UpdateIndexText();
    }

    public ICommand OpenCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand ReindexCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand SaveFavoriteCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand SortCommand { get; }

    // Cabeceras con una flecha en la columna por la que se ordena.
    public string NameHeader => Header(L.T("xl_name"), SearchSort.Name);
    public string PathHeader => Header(L.T("xl_path"), SearchSort.Path);
    public string SizeHeader => Header(L.T("xl_size"), SearchSort.Size);
    public string ModifiedHeader => Header(L.T("xl_modified"), SearchSort.Modified);

    private string Header(string text, SearchSort sort) => _sort == sort ? text + (_descending ? " ▼" : " ▲") : text;

    /// <summary>Ordenar por una columna; pulsarla otra vez invierte el orden (tamaño y fecha empiezan por lo mayor).</summary>
    public void SortBy(SearchSort sort)
    {
        _descending = _sort == sort ? !_descending : sort is SearchSort.Size or SearchSort.Modified;
        _sort = sort;
        _lastIds = Array.Empty<int>();
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(PathHeader));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(ModifiedHeader));
        Run(false);
    }

    public IReadOnlyList<FavoriteSearch> Favorites => App.Settings.SearchFavorites ?? SavedSearches.Defaults(L.T);
    public IReadOnlyList<string> History => App.Settings.SearchHistory ?? new List<string>();

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? "")) return;
            Run(true);
            _historyTimer.Stop();
            if (_query.Trim().Length > 0) _historyTimer.Start();
            RelayCommand.RefreshAll();
        }
    }

    public bool MatchPath { get => _matchPath; set { if (SetProperty(ref _matchPath, value)) Run(false); } }
    public ResultList Results { get => _results; private set => SetProperty(ref _results, value); }
    public ResultRow? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) RelayCommand.RefreshAll(); } }
    public string ResultText { get => _resultText; private set => SetProperty(ref _resultText, value); }
    public string IndexText { get => _indexText; private set => SetProperty(ref _indexText, value); }

    private string? _indexTip;
    public string? IndexTip { get => _indexTip; private set => SetProperty(ref _indexTip, value); }
    public bool HasIndex => DesktopIndex.Index is not null;

    /// <summary>Panel de vista previa a la derecha (Alt+P).</summary>
    public bool ShowPreview { get => App.Settings.ShowPreview; set { App.Settings.ShowPreview = value; App.Settings.Save(); OnPropertyChanged(); } }

    public void OnActivated()
    {
        _ = DesktopIndex.StartAsync();
        _ = Documents.StartAsync();
    }

    /// <summary>Buscar dentro del texto de los documentos («contenido:»).</summary>
    public bool SearchContent { get => App.Settings.SearchContent; set { _ = Documents.SetContentAsync(value); OnPropertyChanged(); } }

    /// <summary>Leer imágenes y PDF escaneados con Tesseract.</summary>
    public bool SearchOcr
    {
        get => Documents.OcrEnabled;
        set
        {
            if (value && !OcrService.IsAvailable) { _ = Dialogs.InfoAsync(L.T("docr_unavailable")); OnPropertyChanged(); return; }
            _ = Documents.SetOcrAsync(value);
            OnPropertyChanged();
        }
    }

    public void Open(ResultRow row)
    {
        Remember();
        Platform.Open(row.FullPath);
    }

    public void ShowInFolder(ResultRow row)
    {
        Remember();
        Platform.ShowInFolder(row.FullPath);
    }

    public void Apply(string query, bool? matchPath = null)
    {
        if (matchPath is { } m) MatchPath = m;
        Query = query;
        Remember();
    }

    private void Remember()
    {
        _historyTimer.Stop();
        if (Query.Trim().Length == 0) return;
        App.Settings.SearchHistory = SavedSearches.AddToHistory(App.Settings.SearchHistory, Query);
        App.Settings.Save();
        OnPropertyChanged(nameof(History));
    }

    private void Run(bool incremental)
    {
        var index = DesktopIndex.Index;
        OnPropertyChanged(nameof(HasIndex));
        if (index is null) { Results = ResultList.Empty; return; }
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        string text = Query;
        var query = SearchQuery.Parse(text, ignoreAccents: true, matchPath: MatchPath, providers: Documents.Providers);
        bool refine = incremental && !MatchPath && SearchQuery.IsRefinement(_lastQuery, text) && _lastIds.Length > 0;
        var previous = _lastIds;
        var sort = _sort;
        bool descending = _descending;
        var watch = Stopwatch.StartNew();
        Task.Run(() =>
            {
                // Al seguir escribiendo se filtra lo anterior, que ya está en el orden elegido.
                if (refine) return index.SearchWithin(previous, query, cts.Token);
                var ids = index.Search(query, cts.Token);
                return sort != SearchSort.Name || descending ? index.Sort(ids, sort, descending) : ids;
            }, cts.Token)
            .ContinueWith(task =>
            {
                if (cts.IsCancellationRequested || task.IsCanceled || task.IsFaulted) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _lastQuery = text;
                    _lastIds = task.Result;
                    Results = new ResultList(index, task.Result);
                    ResultText = L.F("search_results", task.Result.Length, watch.Elapsed.TotalMilliseconds);
                });
            }, TaskScheduler.Default);
    }

    private void UpdateIndexText()
    {
        var index = DesktopIndex.Index;
        IndexText = DesktopIndex.IsBuilding
            ? (index is null ? L.F("search_building_first", DesktopIndex.Progress) : L.F("dsearch_updating", index.Count, DesktopIndex.Progress))
            : index is not null ? L.F("dsearch_indexed", index.Count, string.Join(", ", index.Roots)) : L.T("search_not_started");
        if (Documents.IsUpdating && index is not null)
            IndexText += " · " + (Documents.Progress.Total > 0 ? L.F("search_content_reading", Documents.Progress.Done, Documents.Progress.Total) : L.T("search_docs_checking"));
        else if (Documents.Content.Count > 0) IndexText += " · " + L.F("search_content_count", Documents.Content.WithText);
        if (DesktopIndex.IsLimited) IndexText += " · ⚠ " + L.T("dsearch_watch_limited");
        IndexTip = DesktopIndex.IsLimited ? L.T("dsearch_watch_limited_tip") : null;
        OnPropertyChanged(nameof(HasIndex));
        if (_wasBuilding != DesktopIndex.IsBuilding)
        {
            _wasBuilding = DesktopIndex.IsBuilding;
            RelayCommand.RefreshAll(); // solo cuando cambia (habilita «Reindexar»)
        }
    }

    public void OnLanguageChanged()
    {
        UpdateIndexText();
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(PathHeader));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(ModifiedHeader));
        OnPropertyChanged(nameof(Favorites));
    }
}
