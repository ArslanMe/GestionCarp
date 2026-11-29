using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;

namespace GestionCarp.App.ViewModels;

public sealed class ExplorerViewModel : ObservableObject
{
    private const int PreviewLimit = 300_000;

    private readonly Action<IEnumerable<string>> _sendToRenamer;
    private readonly Action<string> _sendToSubtitles;
    private readonly Action<string, string?> _sendToStructure;
    private readonly Action<string> _sendToCleanup;

    private string _rootPath = "";
    private int _maxDepth;
    private bool _includeFiles = true;
    private bool _includeHidden;
    private string _excludePatterns = ".git; node_modules; $RECYCLE.BIN; System Volume Information";
    private string _filePatterns = "";
    private bool _isScanning;
    private string _status = L.T("exp_status_initial");
    private TreeExportFormat _exportFormat = TreeExportFormat.Text;
    private bool _exportIncludeFiles = true;
    private bool _showSizes;
    private bool _showDates;
    private bool _showCounts;
    private int _exportDepth;
    private string _exportPreview = "";
    private TreeNode? _root;
    private TreeNodeViewModel? _selectedNode;
    private readonly TreeDisplay _display;
    private long _minSize;
    private bool _sortBySize;
    private IReadOnlyList<StatRow> _categoryStats = Array.Empty<StatRow>();
    private IReadOnlyList<StatRow> _largestFiles = Array.Empty<StatRow>();
    private string _statsSummary = "";
    private string _treeFilter = "";
    private string _filterInfo = "";
    private readonly System.Windows.Threading.DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CancellationTokenSource? _cts;
    private double _scanSeconds;
    private TreeNode? _mapRoot;
    private TreeNode? _mapSelected;
    private string _mapHover = "";
    private bool _selectingFromMap;
    private string? _previewPath;

    // Instantáneas: «fotos» de la carpeta para ver qué cambió desde entonces.
    private static readonly SnapshotStore Snapshots = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "instantaneas"));
    private TreeSnapshot? _currentSnapshot;
    private SnapshotChoice? _selectedSnapshot;
    private List<SnapshotChange> _allChanges = new();
    private IReadOnlyList<ChangeRow> _changes = Array.Empty<ChangeRow>();
    private string _changesSummary = "";
    private string _changesNote = "";
    private object _changeFilter = "all";
    private bool _changesFilesOnly = true;
    private CancellationTokenSource? _diffCts;
    private ExportProfile? _selectedProfile;
    private bool _applyingProfile;

    public ExplorerViewModel(Action<IEnumerable<string>> sendToRenamer, Action<string> sendToSubtitles, Action<string, string?> sendToStructure,
        Action<string> sendToCleanup)
    {
        _sendToCleanup = sendToCleanup;
        _sendToRenamer = sendToRenamer;
        _sendToSubtitles = sendToSubtitles;
        _sendToStructure = sendToStructure;
        _display = new TreeDisplay(OnNodeSelected);
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); ApplyTreeFilter(); };
        TagService.Store.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (var node in RootNodes) node.RefreshTags();
        });

        BrowseCommand = new RelayCommand(Browse, () => !IsScanning);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsScanning && !string.IsNullOrWhiteSpace(RootPath));
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        CopyCommand = new RelayCommand(Copy, () => _root is not null && !TreeExporter.IsBinary(ExportFormat));
        UseAsTemplateCommand = new RelayCommand(UseAsTemplate, () => _root is not null);
        OpenFileLocationCommand = new RelayCommand(p => { if (p is string path) OpenLocation(path); }, p => p is string);
        SaveCommand = new RelayCommand(Save, () => _root is not null);
        SendToRenamerCommand = new RelayCommand(SendToRenamer, () => _root is not null);
        SendToSubtitlesCommand = new RelayCommand(SendToSubtitles, () => _root is not null);
        OpenInExplorerCommand = new RelayCommand(OpenInExplorer, () => _root is not null);
        SendToCleanupCommand = new RelayCommand(() => { if (ExportRoot is { } root) _sendToCleanup(root.FullPath); }, () => _root is not null);
        SaveProfileCommand = new RelayCommand(SaveProfile);
        DeleteProfileCommand = new RelayCommand(DeleteProfile, () => SelectedProfile is not null);
        SaveSnapshotCommand = new RelayCommand(() => _ = SaveSnapshotAsync(), () => _currentSnapshot is not null && !IsScanning);
        DeleteSnapshotCommand = new RelayCommand(DeleteSnapshot, () => SelectedSnapshot is not null);
        CopyChangesCommand = new RelayCommand(CopyChanges, () => Changes.Count > 0);
        OpenChangeCommand = new RelayCommand(p => { if (p is ChangeRow row) OpenChange(row); }, p => p is ChangeRow);
        MapUpCommand = new RelayCommand(() => SetMapRoot(ParentOf(_mapRoot)), () => _mapRoot is not null && !ReferenceEquals(_mapRoot, _root));
        MapResetCommand = new RelayCommand(() => SetMapRoot(_root), () => _mapRoot is not null && !ReferenceEquals(_mapRoot, _root));
    }

    public ObservableCollection<TreeNodeViewModel> RootNodes { get; } = new();

    public ICommand BrowseCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SendToRenamerCommand { get; }
    public ICommand SendToSubtitlesCommand { get; }
    public ICommand OpenInExplorerCommand { get; }
    public ICommand UseAsTemplateCommand { get; }
    public ICommand OpenFileLocationCommand { get; }
    public ICommand SendToCleanupCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }

    // ---------- Perfiles de exportación ----------

    /// <summary>Combinaciones guardadas de formato y opciones (las de ejemplo hasta que se guarde alguna).</summary>
    public IReadOnlyList<ExportProfile> Profiles => App.Settings.ExportProfiles ?? (_defaultProfiles ??= ExportProfiles.Defaults(L.T));

    private List<ExportProfile>? _defaultProfiles;

    /// <summary>Elegir un perfil aplica sus opciones; cambiar una opción a mano lo deselecciona.</summary>
    public ExportProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!SetProperty(ref _selectedProfile, value) || value is null) return;
            _applyingProfile = true;
            try
            {
                _exportFormat = value.Format;
                _exportIncludeFiles = value.IncludeFiles;
                _showSizes = value.ShowSizes;
                _showDates = value.ShowDates;
                _showCounts = value.ShowCounts;
                _exportDepth = value.MaxDepth;
                foreach (var name in new[] { nameof(ExportFormat), nameof(ExportIncludeFiles), nameof(ShowSizes), nameof(ShowDates), nameof(ShowCounts), nameof(ExportDepth) })
                    OnPropertyChanged(name);
                UpdatePreview();
            }
            finally { _applyingProfile = false; }
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private ExportProfile CurrentProfile(string name) => new()
    {
        Name = name,
        Format = ExportFormat,
        IncludeFiles = ExportIncludeFiles,
        ShowSizes = ShowSizes,
        ShowDates = ShowDates,
        ShowCounts = ShowCounts,
        MaxDepth = ExportDepth,
    };

    /// <summary>Si las opciones ya no son las del perfil elegido, se quita la selección.</summary>
    private void OnExportOptionChanged()
    {
        if (_applyingProfile || _selectedProfile is null) return;
        if (!_selectedProfile.SameOptions(CurrentProfile(""))) { _selectedProfile = null; OnPropertyChanged(nameof(SelectedProfile)); }
    }

    private void SaveProfile()
    {
        var name = Dialogs.Prompt(L.T("prof_save_title"), L.T("prof_save_prompt"), SelectedProfile?.Name ?? "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var profile = CurrentProfile(name.Trim());
        App.Settings.ExportProfiles = ExportProfiles.Save(Profiles, profile);
        App.Settings.Save();
        OnPropertyChanged(nameof(Profiles));
        _selectedProfile = Profiles.FirstOrDefault(p => p.Name == profile.Name);
        OnPropertyChanged(nameof(SelectedProfile));
        Status = L.F("prof_saved", profile.Name);
    }

    private void DeleteProfile()
    {
        if (SelectedProfile is not { } profile || !Dialogs.Confirm(L.F("prof_delete_confirm", profile.Name))) return;
        App.Settings.ExportProfiles = Profiles.Where(p => p.Name != profile.Name).ToList();
        App.Settings.Save();
        _selectedProfile = null;
        OnPropertyChanged(nameof(Profiles));
        OnPropertyChanged(nameof(SelectedProfile));
    }

    public ICommand SaveSnapshotCommand { get; }
    public ICommand DeleteSnapshotCommand { get; }
    public ICommand CopyChangesCommand { get; }
    public ICommand OpenChangeCommand { get; }

    // ---------- Cambios desde una instantánea ----------

    public ObservableCollection<SnapshotChoice> SnapshotList { get; } = new();

    /// <summary>Con qué instantánea anterior se compara el análisis actual.</summary>
    public SnapshotChoice? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set { if (SetProperty(ref _selectedSnapshot, value)) _ = CompareAsync(); }
    }

    public IReadOnlyList<ChangeRow> Changes { get => _changes; private set { if (SetProperty(ref _changes, value)) OnPropertyChanged(nameof(HasChanges)); } }
    public bool HasChanges => Changes.Count > 0;
    public bool HasSnapshots => SnapshotList.Count > 0;
    public string ChangesSummary { get => _changesSummary; private set => SetProperty(ref _changesSummary, value); }
    public string ChangesNote { get => _changesNote; private set => SetProperty(ref _changesNote, value); }

    /// <summary>"all", o un <see cref="ChangeKind"/>.</summary>
    public object ChangeFilter { get => _changeFilter; set { if (SetProperty(ref _changeFilter, value)) ApplyChangeFilter(); } }

    public bool ChangesFilesOnly { get => _changesFilesOnly; set { if (SetProperty(ref _changesFilesOnly, value)) ApplyChangeFilter(); } }

    public bool AutoSnapshots
    {
        get => App.Settings.AutoSnapshots;
        set { App.Settings.AutoSnapshots = value; App.Settings.Save(); OnPropertyChanged(); }
    }

    /// <summary>Tras cada análisis: guarda la «foto» (si está activado) y compara con la anterior.</summary>
    private async Task AfterScanAsync(TreeNode root, TreeScanOptions options)
    {
        var taken = DateTime.Now;
        taken = taken.AddTicks(-(taken.Ticks % TimeSpan.TicksPerSecond));
        bool auto = AutoSnapshots;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var snap = TreeSnapshot.FromTree(root, options.IncludeFiles, options.MaxDepth, taken);
                if (auto) Snapshots.SaveIfChanged(snap);
                return snap;
            });
            if (!ReferenceEquals(root, _root)) return; // ya se analizó otra cosa
            _currentSnapshot = snapshot;
            await RefreshSnapshotsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ChangesNote = ex.Message;
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RefreshSnapshotsAsync(string? select = null)
    {
        if (_currentSnapshot is not { } current) return;
        var headers = await Task.Run(() => Snapshots.List(current.Header.RootPath));
        // La del análisis actual no cuenta: se compara con las anteriores.
        headers.RemoveAll(h => h.Taken >= current.Header.Taken);
        SnapshotList.Clear();
        foreach (var h in headers) SnapshotList.Add(new SnapshotChoice(h));
        OnPropertyChanged(nameof(HasSnapshots));
        _selectedSnapshot = null;
        SelectedSnapshot = SnapshotList.FirstOrDefault(s => s.Header.FilePath == select) ?? SnapshotList.FirstOrDefault();
        if (SelectedSnapshot is null)
        {
            _allChanges = new();
            Changes = Array.Empty<ChangeRow>();
            ChangesSummary = L.T(AutoSnapshots ? "chg_first_time" : "chg_no_snapshots");
            ChangesNote = "";
        }
    }

    private async Task CompareAsync()
    {
        _diffCts?.Cancel();
        if (SelectedSnapshot?.Header.FilePath is not { } file || _currentSnapshot is not { } current) return;
        var cts = _diffCts = new CancellationTokenSource();
        ChangesSummary = L.T("chg_comparing");
        try
        {
            var (older, changes) = await Task.Run(() =>
            {
                var old = TreeSnapshot.Load(file);
                return (old, SnapshotDiff.Compare(old, current));
            });
            if (cts.IsCancellationRequested) return;
            _allChanges = changes;
            var s = SnapshotDiff.Summarize(changes, older, current);
            string date = older.Header.Taken.ToString("g", Loc.Current.Culture);
            ChangesSummary = changes.Count == 0
                ? L.F("chg_none", date)
                : L.F("chg_summary", date, s.Added, SizeFormatter.Format(s.AddedBytes), s.Removed, SizeFormatter.Format(s.RemovedBytes),
                      s.Changed, Signed(s.NetDelta));
            ChangesNote = older.Header.IncludesFiles != current.Header.IncludesFiles || older.Header.MaxDepth != current.Header.MaxDepth
                ? L.T("chg_options_differ") : "";
            ApplyChangeFilter();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            ChangesSummary = L.F("chg_load_failed", ex.Message);
        }
    }

    private void ApplyChangeFilter()
    {
        IEnumerable<SnapshotChange> list = _allChanges;
        if (ChangesFilesOnly) list = list.Where(c => !c.IsDirectory);
        if (ChangeFilter is ChangeKind kind)
            list = kind is ChangeKind.Grown
                ? list.Where(c => c.Kind is ChangeKind.Grown or ChangeKind.Shrunk or ChangeKind.Modified)
                : list.Where(c => c.Kind == kind);
        Changes = list.Take(20_000).Select(c => new ChangeRow(c)).ToList();
        CommandManager.InvalidateRequerySuggested();
    }

    internal static string Signed(long bytes) => (bytes > 0 ? "+" : bytes < 0 ? "−" : "") + SizeFormatter.Format(Math.Abs(bytes));

    private async Task SaveSnapshotAsync()
    {
        if (_currentSnapshot is not { } current) return;
        string? previous = SelectedSnapshot?.Header.FilePath;
        try
        {
            await Task.Run(() => Snapshots.Save(current));
            Status = L.T("chg_saved");
            // A partir de ahora se compara con esta (los cambios siguientes se verán en el próximo análisis).
            await RefreshSnapshotsAsync(previous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message);
        }
    }

    private void DeleteSnapshot()
    {
        if (SelectedSnapshot is not { } snapshot) return;
        if (!Dialogs.Confirm(L.F("chg_delete_confirm", snapshot.Label))) return;
        Snapshots.Delete(snapshot.Header);
        _ = RefreshSnapshotsAsync();
    }

    private void CopyChanges()
    {
        var lines = new List<string> { ChangesSummary, "" };
        lines.AddRange(Changes.Select(r => $"{r.KindText}\t{r.Path}\t{r.Before}\t{r.After}\t{r.DeltaText}"));
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, lines));
            Status = L.F("exp_copied", lines.Count);
        }
        catch (Exception ex)
        {
            Dialogs.Error(L.F("exp_copy_failed", ex.Message));
        }
    }

    /// <summary>Doble clic en un cambio: lo muestra en el Explorador de Windows (o su carpeta, si se borró).</summary>
    private void OpenChange(ChangeRow row)
    {
        if (_root is null) return;
        string path = Path.Combine(_root.FullPath, row.Path);
        while (!File.Exists(path) && !Directory.Exists(path) && path.Length > _root.FullPath.Length)
            path = Path.GetDirectoryName(path) ?? _root.FullPath;
        OpenLocation(path);
    }

    public ICommand MapUpCommand { get; }
    public ICommand MapResetCommand { get; }

    // ---------- Mapa de bloques ----------

    /// <summary>La carpeta que muestra el mapa (la seleccionada en el árbol, o a la que se acercó con doble clic).</summary>
    public TreeNode? MapRoot { get => _mapRoot; private set { if (SetProperty(ref _mapRoot, value)) OnPropertyChanged(nameof(MapTitle)); } }

    /// <summary>Lo que se resalta en el mapa (lo seleccionado en el árbol).</summary>
    public TreeNode? MapSelected { get => _mapSelected; private set => SetProperty(ref _mapSelected, value); }

    /// <summary>Lo que muestra la pestaña «Vista previa» (lo seleccionado en el árbol o en el mapa).</summary>
    public string? PreviewPath { get => _previewPath; private set => SetProperty(ref _previewPath, value); }

    /// <summary>Información del bloque bajo el ratón.</summary>
    public string MapHover { get => _mapHover; private set => SetProperty(ref _mapHover, value); }

    public string MapTitle => MapRoot is { } map && _root is not null
        ? L.F("map_title", RelativeName(map), SizeFormatter.Format(map.Size))
        : "";

    public bool HasMap => _root is not null && _root.Size > 0;

    private string RelativeName(TreeNode node)
    {
        if (_root is null || ReferenceEquals(node, _root)) return node.Name;
        return _root.Name + Path.DirectorySeparatorChar + Path.GetRelativePath(_root.FullPath, node.FullPath);
    }

    private TreeNode? ParentOf(TreeNode? node)
    {
        if (_root is null || node is null) return _root;
        var path = TreeNodePaths.PathTo(_root, node);
        return path is { Count: > 1 } ? path[^2] : _root;
    }

    private void SetMapRoot(TreeNode? node)
    {
        MapRoot = node ?? _root;
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>El ratón pasa por un bloque del mapa.</summary>
    public void OnMapHover(TreeNode? node)
    {
        if (node is null || MapRoot is not { } map || map.Size <= 0)
        {
            MapHover = "";
            return;
        }
        string what = node.IsDirectory ? L.F("map_hover_folder", node.FileCount) : "";
        MapHover = L.F("map_hover", RelativeName(node), SizeFormatter.Format(node.Size), 100.0 * node.Size / map.Size) + what;
    }

    /// <summary>Clic en un bloque: se selecciona en el árbol (sin cambiar lo que muestra el mapa).</summary>
    public void OnMapClicked(TreeNode node)
    {
        _selectingFromMap = true;
        try { SelectInTree(node); }
        finally { _selectingFromMap = false; }
        MapSelected = node;
        PreviewPath = node.FullPath;
    }

    /// <summary>Doble clic: el mapa se acerca a la carpeta que contiene el bloque (un nivel por debajo del actual).</summary>
    public void OnMapDoubleClicked(TreeNode node)
    {
        if (MapRoot is not { } map) return;
        var path = TreeNodePaths.PathTo(map, node);
        if (path is not { Count: > 1 }) return;
        var target = path[1];
        if (!target.IsDirectory) return;
        SetMapRoot(target);
        _selectingFromMap = true;
        try { SelectInTree(target); }
        finally { _selectingFromMap = false; }
        MapSelected = target;
    }

    /// <summary>Abre en el Explorador de Windows la ubicación de un bloque.</summary>
    public void OpenMapLocation(TreeNode node) => OpenLocation(node.FullPath);

    /// <summary>Despliega el árbol hasta el nodo y lo selecciona (o su carpeta más cercana visible).</summary>
    private void SelectInTree(TreeNode node)
    {
        if (_root is null || RootNodes.Count == 0) return;
        var path = TreeNodePaths.PathTo(_root, node);
        if (path is null) return;
        var current = RootNodes[0];
        for (int i = 1; i < path.Count; i++)
        {
            current.IsExpanded = true;
            var next = current.Children.FirstOrDefault(c => ReferenceEquals(c.Node, path[i]));
            if (next is null) break; // oculto por el filtro o el tamaño mínimo
            current = next;
        }
        if (_selectedNode is not null && !ReferenceEquals(_selectedNode, current)) _selectedNode.IsSelected = false;
        current.IsSelected = true;
        if (ReferenceEquals(_selectedNode, current)) return;
        OnNodeSelected(current);
    }

    // ---------- Vista del árbol: orden y filtro por tamaño ----------

    /// <summary>Oculta en el árbol y en la exportación lo que sea más pequeño (en bytes).</summary>
    public long MinSize
    {
        get => _minSize;
        set { if (SetProperty(ref _minSize, value)) ApplyDisplayChange(); }
    }

    public bool SortBySize
    {
        get => _sortBySize;
        set { if (SetProperty(ref _sortBySize, value)) ApplyDisplayChange(); }
    }

    public IReadOnlyList<StatRow> CategoryStats { get => _categoryStats; private set => SetProperty(ref _categoryStats, value); }
    public IReadOnlyList<StatRow> LargestFiles { get => _largestFiles; private set => SetProperty(ref _largestFiles, value); }
    public string StatsSummary { get => _statsSummary; private set => SetProperty(ref _statsSummary, value); }
    public bool HasStats => CategoryStats.Count > 0;

    /// <summary>Filtro instantáneo del árbol (misma sintaxis que la pestaña Buscar).</summary>
    public string TreeFilter
    {
        get => _treeFilter;
        set
        {
            if (!SetProperty(ref _treeFilter, value ?? "")) return;
            _filterTimer.Stop();
            _filterTimer.Start();
        }
    }

    public string FilterInfo { get => _filterInfo; private set => SetProperty(ref _filterInfo, value); }

    private void ApplyTreeFilter()
    {
        if (_root is null) return;
        if (TreeFilter.Trim().Length == 0)
        {
            _display.Visible = null;
            FilterInfo = "";
            RebuildTree();
            return;
        }

        var query = GestionCarp.Core.Search.SearchQuery.Parse(TreeFilter);
        var visible = new HashSet<TreeNode>(ReferenceEqualityComparer.Instance);
        int matches = 0;

        // Recorre el árbol: un nodo se ve si coincide o si contiene algo que coincide.
        bool Visit(TreeNode node)
        {
            bool self = query.IsMatch(node.Name, node.IsDirectory, node.Size, node.LastModified, node.FullPath);
            bool any = false;
            foreach (var child in node.Children) any |= Visit(child);
            if (self) matches++;
            if (!self && !any) return false;
            visible.Add(node);
            // Se despliegan las carpetas que llevan a lo encontrado (con un límite, por si son miles).
            if (any && node.IsDirectory && _display.Expanded.Count < 400) _display.Expanded.Add(node.FullPath);
            return true;
        }

        Visit(_root);
        visible.Add(_root);
        _display.Visible = visible;
        FilterInfo = L.F("filter_matches", matches);
        RebuildTree();
    }

    private void ApplyDisplayChange()
    {
        _display.MinSize = MinSize;
        _display.SortBySize = SortBySize;
        RebuildTree();
        UpdatePreview();
    }

    private void RebuildTree()
    {
        string? selected = _selectedNode?.Node.FullPath;
        RootNodes.Clear();
        _selectedNode = null;
        if (_root is null) return;
        _display.Expanded.Add(_root.FullPath);
        RootNodes.Add(new TreeNodeViewModel(_root, _display, _root.Size));
        if (selected is not null) Reselect(RootNodes[0], selected);
    }

    /// <summary>Vuelve a seleccionar la carpeta que estaba elegida (si sigue visible).</summary>
    private static bool Reselect(TreeNodeViewModel node, string path)
    {
        if (string.Equals(node.Node.FullPath, path, StringComparison.OrdinalIgnoreCase))
        {
            node.IsSelected = true;
            return true;
        }
        if (!node.IsExpanded) return false;
        return node.Children.Any(child => Reselect(child, path));
    }

    private void UpdateStatistics()
    {
        var root = ExportRoot;
        if (root is null)
        {
            CategoryStats = Array.Empty<StatRow>();
            LargestFiles = Array.Empty<StatRow>();
            StatsSummary = "";
        }
        else
        {
            var (categories, largest, summary) = StatisticsBuilder.Build(root);
            CategoryStats = categories;
            LargestFiles = largest;
            StatsSummary = categories.Count == 0 ? L.T("stats_no_files") : L.F("stats_title", root.Name) + " · " + summary;
        }
        OnPropertyChanged(nameof(HasStats));
    }

    private static void OpenLocation(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
    }

    // ---------- Opciones de análisis ----------

    public string RootPath { get => _rootPath; set => SetProperty(ref _rootPath, value); }
    public int MaxDepth { get => _maxDepth; set => SetProperty(ref _maxDepth, Math.Max(0, value)); }
    public bool IncludeFiles { get => _includeFiles; set => SetProperty(ref _includeFiles, value); }
    public bool IncludeHidden { get => _includeHidden; set => SetProperty(ref _includeHidden, value); }
    public string ExcludePatterns { get => _excludePatterns; set => SetProperty(ref _excludePatterns, value); }
    public string FilePatterns { get => _filePatterns; set => SetProperty(ref _filePatterns, value); }

    public bool IsScanning { get => _isScanning; private set => SetProperty(ref _isScanning, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    // ---------- Opciones de exportación ----------

    public TreeExportFormat ExportFormat { get => _exportFormat; set { if (SetProperty(ref _exportFormat, value)) { OnExportOptionChanged(); UpdatePreview(); } } }
    public bool ExportIncludeFiles { get => _exportIncludeFiles; set { if (SetProperty(ref _exportIncludeFiles, value)) { OnExportOptionChanged(); UpdatePreview(); } } }
    public bool ShowSizes { get => _showSizes; set { if (SetProperty(ref _showSizes, value)) { OnExportOptionChanged(); UpdatePreview(); } } }
    public bool ShowDates { get => _showDates; set { if (SetProperty(ref _showDates, value)) { OnExportOptionChanged(); UpdatePreview(); } } }
    public bool ShowCounts { get => _showCounts; set { if (SetProperty(ref _showCounts, value)) { OnExportOptionChanged(); UpdatePreview(); } } }
    public int ExportDepth { get => _exportDepth; set { if (SetProperty(ref _exportDepth, Math.Max(0, value))) { OnExportOptionChanged(); UpdatePreview(); } } }

    public string ExportPreview { get => _exportPreview; private set => SetProperty(ref _exportPreview, value); }

    public bool HasTree => _root is not null;

    public string ExportTitle => ExportRoot is { } root
        ? (ReferenceEquals(root, _root)
              ? L.T("exp_export_root")
              : L.F("exp_export_selected", root.Name))
          + (TreeExporter.IsBinary(ExportFormat) ? "\n" + L.T("exp_binary_preview") : "")
        : "";

    /// <summary>Exporta la carpeta seleccionada en el árbol, o la raíz si no hay selección.</summary>
    private TreeNode? ExportRoot => _selectedNode?.Node is { IsDirectory: true } selected ? selected : _root;

    private void Browse()
    {
        var folder = Dialogs.PickFolder(L.T("exp_pick_folder"), RootPath);
        if (folder is null) return;
        RootPath = folder;
        _ = ScanAsync();
    }

    public async Task ScanAsync()
    {
        string path = RootPath.Trim().Trim('"');
        if (!Directory.Exists(path))
        {
            Status = L.F("folder_not_exists", path);
            return;
        }

        var options = new TreeScanOptions
        {
            MaxDepth = MaxDepth,
            IncludeFiles = IncludeFiles,
            IncludeHidden = IncludeHidden,
            ExcludePatterns = WildcardPattern.SplitList(ExcludePatterns),
            FilePatterns = WildcardPattern.SplitList(FilePatterns),
        };

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsScanning = true;
        Status = L.T("exp_scanning");
        var progress = new Progress<int>(n => { if (IsScanning) Status = L.F("exp_scanning_n", n); });
        var watch = Stopwatch.StartNew();

        try
        {
            var root = await Task.Run(() => TreeScanner.Scan(path, options, progress, token), token);
            _root = root;
            _selectedNode = null;
            _display.Expanded.Clear();
            _display.Visible = null;
            if (TreeFilter.Trim().Length > 0) ApplyTreeFilter(); else RebuildTree();
            OnPropertyChanged(nameof(HasTree));
            OnPropertyChanged(nameof(HasMap));
            MapSelected = null;
            MapRoot = null;
            SetMapRoot(root);
            UpdatePreview();
            _currentSnapshot = null;
            _ = AfterScanAsync(root, options);
            _scanSeconds = watch.Elapsed.TotalSeconds;
            Status = DoneStatus();
            RememberFolder(path);
        }
        catch (OperationCanceledException)
        {
            Status = L.T("exp_cancelled");
        }
        catch (Exception ex)
        {
            Status = L.F("exp_error", ex.Message);
        }
        finally
        {
            IsScanning = false;
            _cts.Dispose();
            _cts = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Apunta la carpeta en «recientes» (las 8 últimas, sin repetir).</summary>
    private static void RememberFolder(string path)
    {
        var list = App.Settings.RecentFolders;
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > 8) list.RemoveRange(8, list.Count - 8);
        App.Settings.Save();
    }

    private string DoneStatus() => _root is null
        ? L.T("exp_status_initial")
        : L.F("exp_done", _root.FolderCount, _root.FileCount, SizeFormatter.Format(_root.Size), _scanSeconds);

    public void OnLanguageChanged()
    {
        if (!IsScanning) Status = DoneStatus();
        foreach (var node in RootNodes) node.RefreshTexts();
        OnPropertyChanged(nameof(MapTitle));
        if (App.Settings.ExportProfiles is null) { _defaultProfiles = null; _selectedProfile = null; OnPropertyChanged(nameof(Profiles)); OnPropertyChanged(nameof(SelectedProfile)); }
        UpdatePreview();
    }

    private void OnNodeSelected(TreeNodeViewModel node)
    {
        _selectedNode = node;
        UpdatePreview();
        PreviewPath = node.Node.FullPath;
        if (_selectingFromMap) return;
        MapSelected = node.Node;
        if (node.Node.IsDirectory) SetMapRoot(node.Node);
        else if (MapRoot is null || TreeNodePaths.PathTo(MapRoot, node.Node) is null) SetMapRoot(ParentOf(node.Node));
    }

    private TreeExportOptions CurrentExportOptions() => new()
    {
        Format = ExportFormat,
        IncludeFiles = ExportIncludeFiles,
        ShowSizes = ShowSizes,
        ShowDates = ShowDates,
        ShowCounts = ShowCounts,
        MaxDepth = ExportDepth,
        MinSize = MinSize,
        SortBySize = SortBySize,
    };

    private string BuildExport() => ExportRoot is { } root ? TreeExporter.Export(root, CurrentExportOptions()) : "";

    private void UpdatePreview()
    {
        OnPropertyChanged(nameof(ExportTitle));
        UpdateStatistics();
        string text = BuildExport();
        ExportPreview = text.Length <= PreviewLimit
            ? text
            : text[..PreviewLimit] + "\n\n" + L.T("exp_preview_cut");
    }

    private void Copy()
    {
        string text = BuildExport();
        try
        {
            Clipboard.SetText(text);
            Status = L.F("exp_copied", text.Split('\n').Length);
        }
        catch (Exception ex)
        {
            Dialogs.Error(L.F("exp_copy_failed", ex.Message));
        }
    }

    private void Save()
    {
        var root = ExportRoot;
        if (root is null) return;
        string ext = TreeExporter.FileExtension(ExportFormat);
        string filter = ExportFormat switch
        {
            TreeExportFormat.Markdown => "Markdown (*.md)|*.md",
            TreeExportFormat.Json => "JSON (*.json)|*.json",
            TreeExportFormat.Html => "HTML (*.html)|*.html",
            TreeExportFormat.Excel => "Excel (*.xlsx)|*.xlsx",
            TreeExportFormat.Word => "Word (*.docx)|*.docx",
            _ => L.T("exp_filter_text") + " (*.txt)|*.txt",
        };
        string name = L.F("exp_save_name", FileNameSafe(root.Name)) + ext;
        var path = Dialogs.SaveFile(L.T("exp_save_title"), name, filter + "|" + L.T("dlg_filter_all") + "|*.*");
        if (path is null) return;
        try
        {
            TreeExporter.SaveToFile(root, CurrentExportOptions(), path);
            Status = L.F("exp_saved", path);
        }
        catch (Exception ex)
        {
            Dialogs.Error(L.F("exp_save_failed", ex.Message));
        }
    }

    private static string FileNameSafe(string name)
        => string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim() is { Length: > 0 } s ? s : L.T("exp_root_name");

    private TreeNode? SelectedOrRoot => _selectedNode?.Node ?? _root;

    /// <summary>Lo seleccionado en el árbol (para el menú de etiquetas).</summary>
    public IReadOnlyCollection<string> SelectedPaths => _selectedNode is { } n ? new[] { n.Node.FullPath } : Array.Empty<string>();

    private void SendToRenamer()
    {
        var node = SelectedOrRoot;
        if (node is null) return;
        if (!node.IsDirectory)
        {
            _sendToRenamer(new[] { node.FullPath });
            return;
        }

        try
        {
            var files = Directory.EnumerateFiles(node.FullPath).ToList();
            if (files.Count == 0)
            {
                Dialogs.Info(L.T("exp_no_files"));
                return;
            }
            _sendToRenamer(files);
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
    }

    /// <summary>Lleva las carpetas de la estructura a «Crear carpetas» para repetirla en otro sitio.</summary>
    private void UseAsTemplate()
    {
        var root = ExportRoot;
        if (root is null) return;
        string text = TreeExporter.Export(root, new TreeExportOptions
        {
            Format = TreeExportFormat.Text,
            IncludeFiles = false,
            MaxDepth = ExportDepth,
        });
        _sendToStructure(text, Path.GetDirectoryName(root.FullPath));
    }

    private void SendToSubtitles()
    {
        var node = SelectedOrRoot;
        if (node is null) return;
        _sendToSubtitles(node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath)!);
    }

    private void OpenInExplorer()
    {
        var node = SelectedOrRoot;
        if (node is null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{node.FullPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
    }
}

/// <summary>Una instantánea en el desplegable «Comparar con».</summary>
public sealed class SnapshotChoice
{
    public SnapshotChoice(SnapshotHeader header) => Header = header;

    public SnapshotHeader Header { get; }

    public string Label => L.F("chg_snapshot_label", Header.Taken.ToString("g", Loc.Current.Culture),
        SizeFormatter.Format(Header.TotalSize), Header.FileCount);

    public override string ToString() => Label;
}

/// <summary>Una fila de la lista de cambios.</summary>
public sealed class ChangeRow
{
    public ChangeRow(SnapshotChange change) => Change = change;

    public SnapshotChange Change { get; }
    public string Path => Change.RelativePath;

    public string Icon => Change.Kind switch
    {
        ChangeKind.Added => "＋",
        ChangeKind.Removed => "−",
        ChangeKind.Grown => "▲",
        ChangeKind.Shrunk => "▼",
        _ => "✎",
    };

    public string KindText => L.T(Change.Kind switch
    {
        ChangeKind.Added => "chg_added",
        ChangeKind.Removed => "chg_removed",
        ChangeKind.Grown => "chg_grown",
        ChangeKind.Shrunk => "chg_shrunk",
        _ => "chg_modified",
    });

    public string TypeIcon => Change.IsDirectory ? "📁" : "📄";
    public string Before => Change.Kind == ChangeKind.Added ? "" : SizeFormatter.Format(Change.OldSize);
    public string After => Change.Kind == ChangeKind.Removed ? "" : SizeFormatter.Format(Change.NewSize);
    public string DeltaText => Change.Delta == 0 ? "" : ExplorerViewModel.Signed(Change.Delta);

    /// <summary>Color según el tipo de cambio (verde nuevo, rojo borrado, ámbar creció, azul encogió).</summary>
    public System.Windows.Media.Brush Color => Change.Kind switch
    {
        ChangeKind.Added => Brushes.Added,
        ChangeKind.Removed => Brushes.Removed,
        ChangeKind.Grown => Brushes.Grown,
        ChangeKind.Shrunk => Brushes.Shrunk,
        _ => Brushes.Modified,
    };

    private static class Brushes
    {
        public static readonly System.Windows.Media.Brush Added = Make(0x16, 0xA3, 0x4A);
        public static readonly System.Windows.Media.Brush Removed = Make(0xDC, 0x26, 0x26);
        public static readonly System.Windows.Media.Brush Grown = Make(0xD9, 0x77, 0x06);
        public static readonly System.Windows.Media.Brush Shrunk = Make(0x25, 0x63, 0xEB);
        public static readonly System.Windows.Media.Brush Modified = Make(0x94, 0xA3, 0xB8);

        private static System.Windows.Media.Brush Make(byte r, byte g, byte b)
        {
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
