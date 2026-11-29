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
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GestionCarp.App.Services;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;

namespace GestionCarp.App.ViewModels;

/// <summary>Pestaña «Buscar»: resultados instantáneos al escribir, al estilo de Everything.</summary>
public sealed class SearchViewModel : ObservableObject
{
    private readonly Action<IEnumerable<string>> _sendToRenamer;
    private readonly Action<string> _exploreFolder;
    private readonly DispatcherTimer _liveRefresh;
    private string _query = "";
    private bool _matchPath;
    private ResultList _results = ResultList.Empty;
    private string _resultText = "";
    private string _indexText = "";
    private SearchSort _sort = SearchSort.Name;
    private bool _descending;
    private CancellationTokenSource? _cts;
    private string _lastQuery = "";
    private int[] _lastIds = Array.Empty<int>();
    private SearchResultRow? _selected;
    private string _driveMessage = "";
    private readonly DispatcherTimer _historyTimer;

    public SearchViewModel(Action<IEnumerable<string>> sendToRenamer, Action<string> exploreFolder)
    {
        _sendToRenamer = sendToRenamer;
        _exploreFolder = exploreFolder;
        SearchIndexService.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(OnIndexChanged);
        DocumentIndexService.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            UpdateIndexText();
            // Si se está buscando por documentos, se refresca cuando el catálogo cambia.
            if (UsesDocuments && !DocumentIndexService.IsUpdating) RunSearch(incremental: false);
        });
        // Al poner o quitar etiquetas se repintan los resultados (y si se busca por «tag:», cambian).
        TagService.Store.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(Query, @"(^|\s|!)(tag|etiqueta):", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                RunSearch(incremental: false);
            else
                Results.RefreshTags(); // solo se repintan los puntos, sin perder la selección
        });
        SearchIndexService.DriveChanged += (_, e) => Application.Current?.Dispatcher.BeginInvoke(() =>
            DriveMessage = L.F(e.Connected ? "search_drive_connected" : "search_drive_removed", e.Root));
        _liveRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _liveRefresh.Tick += (_, _) => { _liveRefresh.Stop(); RunSearch(incremental: false); };
        // Una búsqueda que se deja quieta unos segundos pasa al historial.
        _historyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _historyTimer.Tick += (_, _) => { _historyTimer.Stop(); RememberQuery(); };

        OpenCommand = new RelayCommand(p => { RememberQuery(); Open(Rows(p)); }, p => Rows(p).Count > 0);
        OpenLocationCommand = new RelayCommand(p => { RememberQuery(); OpenLocation(Rows(p)); }, p => Rows(p).Count > 0);
        CopyPathCommand = new RelayCommand(p => CopyText(Rows(p).Select(r => r.FullPath)), p => Rows(p).Count > 0);
        CopyNameCommand = new RelayCommand(p => CopyText(Rows(p).Select(r => r.Name)), p => Rows(p).Count > 0);
        SendToRenamerCommand = new RelayCommand(p => _sendToRenamer(Rows(p).Select(r => r.FullPath).ToList()), p => Rows(p).Count > 0);
        ExploreCommand = new RelayCommand(p => { var r = Rows(p).FirstOrDefault(); if (r is not null) _exploreFolder(r.IsDirectory ? r.FullPath : r.Folder); },
            p => Rows(p).Count > 0);
        ReindexCommand = new RelayCommand(() => _ = SearchIndexService.RebuildAsync());
        LocationsCommand = new RelayCommand(EditLocations);
        ClearCommand = new RelayCommand(() => Query = "");
        UpdateIndexText();
    }

    public ICommand OpenCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand CopyNameCommand { get; }
    public ICommand SendToRenamerCommand { get; }
    public ICommand ExploreCommand { get; }
    public ICommand ReindexCommand { get; }
    public ICommand LocationsCommand { get; }
    public ICommand ClearCommand { get; }

    /// <summary>El texto de búsqueda: cada cambio filtra al instante.</summary>
    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? "")) return;
            RunSearch(incremental: true);
            _historyTimer.Stop();
            if (_query.Trim().Length > 0) _historyTimer.Start();
        }
    }

    /// <summary>Buscar las palabras en la ruta completa, no solo en el nombre (Ctrl+U).</summary>
    public bool MatchPath
    {
        get => _matchPath;
        set { if (SetProperty(ref _matchPath, value)) RunSearch(incremental: false); }
    }

    public ResultList Results { get => _results; private set => SetProperty(ref _results, value); }
    public string ResultText { get => _resultText; private set => SetProperty(ref _resultText, value); }
    public string IndexText { get => _indexText; private set => SetProperty(ref _indexText, value); }
    public bool IsBuilding => SearchIndexService.IsBuilding;
    public bool HasIndex => SearchIndexService.Index is not null;
    public SearchResultRow? Selected { get => _selected; set => SetProperty(ref _selected, value); }

    /// <summary>Panel de vista previa a la derecha de los resultados (Alt+P).</summary>
    public bool ShowPreview
    {
        get => App.Settings.SearchPreview;
        set
        {
            if (App.Settings.SearchPreview == value) return;
            App.Settings.SearchPreview = value;
            App.Settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Aviso cuando se conecta o se desconecta una memoria USB o disco extraíble.</summary>
    public string DriveMessage { get => _driveMessage; private set => SetProperty(ref _driveMessage, value); }

    /// <summary>La búsqueda usa «doc:», «titulo:» o «autor:».</summary>
    private bool UsesDocuments => System.Text.RegularExpressions.Regex.IsMatch(Query, @"(^|\s|!)(doc|documento|titulo|título|title|autor|author|contenido|content|conteudo|texto|text):", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Leer también imágenes y PDF escaneados con el OCR de Windows.</summary>
    public bool SearchOcr
    {
        get => DocumentIndexService.OcrEnabled;
        set
        {
            if (value == DocumentIndexService.OcrEnabled) return;
            if (value && !Dialogs.Confirm(L.T("ocr_enable_confirm"))) { OnPropertyChanged(); return; }
            _ = EnableOcrAsync(value);
        }
    }

    private async Task EnableOcrAsync(bool value)
    {
        if (!await DocumentIndexService.SetOcrEnabledAsync(value)) Dialogs.Info(L.T("ocr_unavailable"));
        OnPropertyChanged(nameof(SearchOcr));
    }

    /// <summary>Buscar también dentro del texto de los documentos.</summary>
    public bool SearchContent
    {
        get => DocumentIndexService.ContentEnabled;
        set
        {
            if (value == DocumentIndexService.ContentEnabled) return;
            _ = DocumentIndexService.SetContentEnabledAsync(value);
            OnPropertyChanged();
        }
    }

    public SearchSort Sort => _sort;
    public bool Descending => _descending;

    /// <summary>Al abrir la pestaña por primera vez se prepara el índice.</summary>
    public void OnActivated()
    {
        if (!SearchIndexService.HasStarted) _ = SearchIndexService.StartAsync();
        _ = DocumentIndexService.StartAsync();
    }

    private static IReadOnlyList<SearchResultRow> Rows(object? parameter) => parameter switch
    {
        SearchResultRow row => new[] { row },
        IList list => list.OfType<SearchResultRow>().ToList(),
        _ => Array.Empty<SearchResultRow>(),
    };

    // ---------- Búsqueda ----------

    private void RunSearch(bool incremental)
    {
        var index = SearchIndexService.Index;
        if (index is null)
        {
            Results = ResultList.Empty;
            UpdateResultText(0, 0);
            return;
        }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        string text = Query;
        var query = SearchQuery.Parse(text, ignoreAccents: true, matchPath: MatchPath, providers: new SearchProviders
        {
            Documents = DocumentIndexService.Catalog,
            Content = DocumentIndexService.Content,
            Tags = TagService.Store,
        });
        bool refine = incremental && !MatchPath && SearchQuery.IsRefinement(_lastQuery, text) && _lastIds.Length > 0 && _sort == SearchSort.Name && !_descending;
        var previous = _lastIds;
        var sort = _sort;
        bool descending = _descending;
        var watch = Stopwatch.StartNew();

        Task.Run(() =>
        {
            var ids = refine ? index.SearchWithin(previous, query, cts.Token) : index.Search(query, cts.Token);
            if (sort != SearchSort.Name || descending) ids = index.Sort(ids, sort, descending);
            return ids;
        }, cts.Token).ContinueWith(task =>
        {
            if (cts.IsCancellationRequested || task.IsCanceled || task.IsFaulted) return;
            _lastQuery = text;
            _lastIds = task.Result;
            Results = new ResultList(index, task.Result, query.IsEmpty ? null : query);
            UpdateResultText(task.Result.Length, watch.Elapsed.TotalMilliseconds);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Clic en la cabecera de una columna: ordena (otro clic invierte el sentido).</summary>
    public void SortBy(SearchSort sort)
    {
        _descending = _sort == sort ? !_descending : sort is SearchSort.Size or SearchSort.Modified;
        _sort = sort;
        _lastIds = Array.Empty<int>();
        RunSearch(incremental: false);
    }

    private void OnIndexChanged()
    {
        UpdateIndexText();
        OnPropertyChanged(nameof(IsBuilding));
        OnPropertyChanged(nameof(HasIndex));
        if (SearchIndexService.Index is null) return;
        if (!ReferenceEquals(Results.Index, SearchIndexService.Index))
        {
            _lastIds = Array.Empty<int>();
            RunSearch(incremental: false);
        }
        else
        {
            // Cambios en disco: se refresca la lista sin molestar mientras se escribe.
            _liveRefresh.Stop();
            _liveRefresh.Start();
        }
    }

    private void UpdateResultText(int count, double ms)
        => ResultText = SearchIndexService.Index is null ? "" : L.F("search_results", count, ms);

    private void UpdateIndexText()
    {
        var index = SearchIndexService.Index;
        if (SearchIndexService.IsBuilding)
            IndexText = index is null
                ? L.F("search_building_first", SearchIndexService.BuildProgress)
                : L.F("search_updating", index.Count, SearchIndexService.BuildingRoot ?? "", SearchIndexService.BuildProgress);
        else if (index is not null)
            IndexText = L.F("search_indexed", index.Count, SearchIndexService.RootsDescription(L.T("search_usb")));
        if (DocumentIndexService.IsUpdating && index is not null)
            IndexText += " · " + (DocumentIndexService.Progress.Total > 0
                ? L.F(DocumentIndexService.ReadingContent ? "search_content_reading" : "search_docs_reading", DocumentIndexService.Progress.Done, DocumentIndexService.Progress.Total)
                : L.T("search_docs_checking"));
        else if (DocumentIndexService.Catalog.Count > 0 && index is not null)
            IndexText += " · " + L.F("search_docs_count", DocumentIndexService.Catalog.WithMetadata)
                         + (DocumentIndexService.ContentEnabled ? " · " + L.F("search_content_count", DocumentIndexService.Content.WithText) : "");
        else
            IndexText = SearchIndexService.HasStarted ? L.T("search_preparing") : L.T("search_not_started");
    }

    public void OnLanguageChanged()
    {
        UpdateIndexText();
        UpdateResultText(Results.Count, 0);
    }

    // ---------- Favoritas e historial ----------

    /// <summary>Las búsquedas favoritas (las de ejemplo hasta que se guarde alguna).</summary>
    public IReadOnlyList<FavoriteSearch> Favorites => App.Settings.SearchFavorites ?? SavedSearches.Defaults(L.T);

    /// <summary>Las últimas búsquedas, la más reciente primero.</summary>
    public IReadOnlyList<string> History => App.Settings.SearchHistory ?? new List<string>();

    /// <summary>Repite una búsqueda guardada.</summary>
    public void Apply(string query, bool? matchPath = null)
    {
        if (matchPath is { } path) MatchPath = path;
        Query = query;
        RememberQuery();
    }

    private void RememberQuery()
    {
        _historyTimer.Stop();
        if (Query.Trim().Length == 0) return;
        var updated = SavedSearches.AddToHistory(App.Settings.SearchHistory, Query);
        if (App.Settings.SearchHistory is { } old && old.SequenceEqual(updated)) return;
        App.Settings.SearchHistory = updated;
        App.Settings.Save();
    }

    public void ClearHistory()
    {
        App.Settings.SearchHistory = new List<string>();
        App.Settings.Save();
    }

    /// <summary>Guarda la búsqueda actual en favoritas (Ctrl+D). Pide un nombre.</summary>
    public void SaveCurrentAsFavorite()
    {
        string query = Query.Trim();
        if (query.Length == 0)
        {
            Dialogs.Info(L.T("fav_nothing"));
            return;
        }
        var name = Dialogs.Prompt(L.T("fav_save_title"), L.F("fav_save_prompt", query), query);
        if (string.IsNullOrWhiteSpace(name)) return;
        App.Settings.SearchFavorites = SavedSearches.SaveFavorite(Favorites,
            new FavoriteSearch { Name = name.Trim(), Query = query, MatchPath = MatchPath });
        App.Settings.Save();
        ResultText = L.F("fav_saved", name.Trim());
    }

    public void DeleteFavorite(FavoriteSearch favorite)
    {
        App.Settings.SearchFavorites = Favorites.Where(f => !ReferenceEquals(f, favorite) && f.Name != favorite.Name).ToList();
        App.Settings.Save();
    }

    public void RestoreDefaultFavorites()
    {
        App.Settings.SearchFavorites = null;
        App.Settings.Save();
    }

    // ---------- Acciones ----------

    private static void Open(IReadOnlyList<SearchResultRow> rows)
    {
        foreach (var row in rows.Take(10))
        {
            try { Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Error(ex.Message); break; }
        }
    }

    private static void OpenLocation(IReadOnlyList<SearchResultRow> rows)
    {
        var row = rows.FirstOrDefault();
        if (row is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.FullPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private void CopyText(IEnumerable<string> lines)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, lines));
            ResultText = L.T("search_copied");
        }
        catch (Exception ex) { Dialogs.Error(L.F("exp_copy_failed", ex.Message)); }
    }

    private void EditLocations()
    {
        var window = new Views.LocationsWindow(App.Settings.SearchRoots, App.Settings.SearchRemovable, SearchIndexService.Excludes);
        if (Application.Current.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
        if (window.ShowDialog() != true) return;
        App.Settings.SearchRoots = window.CustomRoots?.ToList();
        App.Settings.SearchRemovable = window.IncludeRemovable;
        App.Settings.SearchExcludes = window.Excludes.ToList();
        App.Settings.Save();
        _ = SearchIndexService.RebuildAsync();
    }
}

/// <summary>Una fila de resultados (se crea solo cuando se muestra).</summary>
public sealed class SearchResultRow : ObservableObject
{
    public SearchResultRow(IndexEntry entry, SearchQuery? query)
    {
        Entry = entry;
        NameParts = Behaviors.Highlight.Split(entry.Name, query?.Highlights(entry.Name) ?? Array.Empty<(int, int)>());
    }

    public IndexEntry Entry { get; }
    public string Name => Entry.Name;

    /// <summary>El nombre partido en trozos, con lo que coincide marcado para resaltarlo.</summary>
    public IReadOnlyList<Behaviors.TextPart> NameParts { get; }
    public string Folder => Entry.Folder;
    public string FullPath => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    public string SizeText => Entry.IsDirectory ? "" : SizeFormatter.Format(Entry.Size);
    public string ModifiedText => Entry.Modified == DateTime.MinValue ? "" : Entry.Modified.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Colores de sus etiquetas.</summary>
    public IReadOnlyList<System.Windows.Media.Brush> TagBrushes => TagService.BrushesFor(Entry.FullPath);

    public void RefreshTags() => OnPropertyChanged(nameof(TagBrushes));

    /// <summary>«Título · Autor» de los documentos (vacío en lo demás).</summary>
    public string DocumentText
    {
        get
        {
            if (Entry.IsDirectory || !DocumentCatalog.IsDocument(Entry.Name) || DocumentIndexService.Catalog.Get(Entry.FullPath) is not { } doc) return "";
            return doc.Title.Length > 0 && doc.Author.Length > 0 ? doc.Title + " · " + doc.Author : doc.Title + doc.Author;
        }
    }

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

/// <summary>
/// Lista virtual de resultados: guarda solo los ids y crea las filas cuando la tabla las pide, así se pueden
/// mostrar cientos de miles de resultados sin esperar.
/// </summary>
public sealed class ResultList : IList, INotifyCollectionChanged
{
    public static readonly ResultList Empty = new(null, Array.Empty<int>(), null);

    private readonly int[] _ids;
    private readonly SearchQuery? _query;
    private readonly Dictionary<int, SearchResultRow> _cache = new();

    public ResultList(IndexSet? index, int[] ids, SearchQuery? query)
    {
        Index = index;
        _ids = ids;
        _query = query;
    }

    public IndexSet? Index { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged { add { } remove { } }

    public int Count => _ids.Length;

    public object? this[int position]
    {
        get
        {
            if (position < 0 || position >= _ids.Length || Index is null) return null;
            if (!_cache.TryGetValue(position, out var row))
            {
                if (_cache.Count > 4000) _cache.Clear();
                row = new SearchResultRow(Index.Get(_ids[position]), _query);
                _cache[position] = row;
            }
            return row;
        }
        set => throw new NotSupportedException();
    }

    /// <summary>Repinta las etiquetas de las filas ya creadas.</summary>
    public void RefreshTags()
    {
        foreach (var row in _cache.Values) row.RefreshTags();
    }

    public int IndexOf(object? value)
    {
        if (value is not SearchResultRow row) return -1;
        foreach (var (position, cached) in _cache)
            if (ReferenceEquals(cached, row)) return position;
        return Array.IndexOf(_ids, row.Entry.Id);
    }

    public bool Contains(object? value) => IndexOf(value) >= 0;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < _ids.Length; i++) yield return this[i];
    }

    public void CopyTo(Array array, int index)
    {
        for (int i = 0; i < _ids.Length; i++) array.SetValue(this[i], index + i);
    }

    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
