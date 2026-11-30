using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;
using GestionCarp.Core.Tree;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>Un nodo del árbol del Explorador (los hijos se crean al desplegarlo).</summary>
public sealed class TreeItemViewModel : ObservableObject
{
    private readonly ExplorerViewModel _owner;
    private readonly long _parentSize;
    private List<TreeItemViewModel>? _children;
    private bool _isExpanded;

    public TreeItemViewModel(TreeNode node, ExplorerViewModel owner, long parentSize)
    {
        Node = node;
        _owner = owner;
        _parentSize = parentSize;
    }

    public TreeNode Node { get; }
    public string Name => Node.Name;
    public string Icon => Node.IsDirectory ? (IsExpanded ? "📂" : "📁") : MediaFiles.Categorize(Node.Name) switch
    {
        FileCategory.Video => "🎬",
        FileCategory.Audio => "🎵",
        FileCategory.Image => "🖼",
        FileCategory.Subtitle => "💬",
        FileCategory.Archive => "📦",
        FileCategory.Program => "⚙",
        _ => "📄",
    };

    public double Fraction => _parentSize <= 0 ? 1 : Math.Clamp((double)Node.Size / _parentSize, 0, 1);
    public string PercentText => (Fraction * 100).ToString(Fraction is > 0 and < 0.1 ? "0.0" : "0", Loc.Current.Culture) + " %";

    public string Details => Node.IsDirectory
        ? L.F("node_files", SizeFormatter.Format(Node.Size), Node.FileCount) + (Node.FolderCount > 0 ? L.F("node_folders", Node.FolderCount) : "")
        : SizeFormatter.Format(Node.Size);

    public IReadOnlyList<Avalonia.Media.IBrush> TagBrushes => Infrastructure.Tags.BrushesFor(Node.FullPath);

    public void RefreshTags()
    {
        OnPropertyChanged(nameof(TagBrushes));
        if (_children is null) return;
        foreach (var child in _children) child.RefreshTags();
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (SetProperty(ref _isExpanded, value)) OnPropertyChanged(nameof(Icon)); }
    }

    /// <summary>Hijos visibles según el filtro y el orden. Se crean al pedirlos.</summary>
    public IReadOnlyList<TreeItemViewModel> Children
        => _children ??= TreeExporter.VisibleChildren(Node, _owner.DisplayOptions)
            .Where(c => _owner.Visible is null || _owner.Visible.Contains(c))
            .Select(c => new TreeItemViewModel(c, _owner, Node.Size))
            .ToList();
}

/// <summary>Pestaña «Explorador»: analizar una carpeta, ver qué ocupa y exportar su estructura.</summary>
public sealed partial class ExplorerViewModel : ObservableObject
{
    private string _rootPath = "";
    private int _maxDepth;
    private bool _includeFiles = true;
    private bool _includeHidden;
    private string _exclude = ".git; node_modules; .cache";
    private bool _isScanning;
    private string _status = L.T("exp_status_initial");
    private TreeNode? _root;
    private TreeItemViewModel? _selected;
    private bool _sortBySize = true;
    private string _filter = "";
    private string _filterInfo = "";
    private Choice _format;
    private bool _exportFiles = true, _showSizes, _showDates, _showCounts;
    private int _exportDepth;
    private string _preview = "";
    private CancellationTokenSource? _cts;
    private readonly Avalonia.Threading.DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public ExplorerViewModel()
    {
        Formats = new[]
        {
            new Choice(TreeExportFormat.Text, "fmt_text"),
            new Choice(TreeExportFormat.Markdown, "fmt_md"),
            new Choice(TreeExportFormat.Json, "fmt_json"),
            new Choice(TreeExportFormat.Html, "fmt_html"),
            new Choice(TreeExportFormat.Excel, "fmt_excel"),
            new Choice(TreeExportFormat.Word, "fmt_word"),
        };
        _format = Formats[0];
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); ApplyFilter(); };
        Tags.Store.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { foreach (var n in RootNodes) n.RefreshTags(); });
        BrowseCommand = new RelayCommand(async () =>
        {
            var folder = await Dialogs.PickFolderAsync(L.T("exp_pick_folder"));
            if (folder is null) return;
            RootPath = folder;
            await ScanAsync();
        }, () => !IsScanning);
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsScanning && RootPath.Trim().Length > 0);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        CopyCommand = new RelayCommand(async () =>
        {
            string text = BuildExport();
            await Dialogs.CopyTextAsync(text);
            Status = L.F("exp_copied", text.Split('\n').Length);
        }, () => _root is not null && !TreeExporter.IsBinary((TreeExportFormat)Format.Value));
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => _root is not null);
        OpenCommand = new RelayCommand(() => { if (SelectedOrRoot is { } n) Platform.ShowInFolder(n.FullPath); }, () => _root is not null);
    }

    public ObservableCollection<TreeItemViewModel> RootNodes { get; } = new();
    public IReadOnlyList<Choice> Formats { get; }

    public ICommand BrowseCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand OpenCommand { get; }

    /// <summary>Al pedir analizar una carpeta desde otra pestaña.</summary>
    public event Action? Scanned;

    public string RootPath { get => _rootPath; set { if (SetProperty(ref _rootPath, value ?? "")) RelayCommand.RefreshAll(); } }
    public int MaxDepth { get => _maxDepth; set => SetProperty(ref _maxDepth, Math.Max(0, value)); }
    public bool IncludeFiles { get => _includeFiles; set => SetProperty(ref _includeFiles, value); }
    public bool IncludeHidden { get => _includeHidden; set => SetProperty(ref _includeHidden, value); }
    public string Exclude { get => _exclude; set => SetProperty(ref _exclude, value ?? ""); }
    public bool IsScanning { get => _isScanning; private set { if (SetProperty(ref _isScanning, value)) RelayCommand.RefreshAll(); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool HasTree => _root is not null;

    public bool SortBySize { get => _sortBySize; set { if (SetProperty(ref _sortBySize, value)) { Rebuild(); UpdatePreview(); } } }

    /// <summary>Filtro instantáneo (misma sintaxis que Buscar).</summary>
    public string Filter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value ?? "")) { _filterTimer.Stop(); _filterTimer.Start(); } }
    }

    public string FilterInfo { get => _filterInfo; private set => SetProperty(ref _filterInfo, value); }

    public Choice Format { get => _format; set { if (value is not null && SetProperty(ref _format, value)) { UpdatePreview(); RelayCommand.RefreshAll(); } } }
    public bool ExportFiles { get => _exportFiles; set { if (SetProperty(ref _exportFiles, value)) UpdatePreview(); } }
    public bool ShowSizes { get => _showSizes; set { if (SetProperty(ref _showSizes, value)) UpdatePreview(); } }
    public bool ShowDates { get => _showDates; set { if (SetProperty(ref _showDates, value)) UpdatePreview(); } }
    public bool ShowCounts { get => _showCounts; set { if (SetProperty(ref _showCounts, value)) UpdatePreview(); } }
    public int ExportDepth { get => _exportDepth; set { if (SetProperty(ref _exportDepth, Math.Max(0, value))) UpdatePreview(); } }
    public string Preview { get => _preview; private set => SetProperty(ref _preview, value); }

    public TreeItemViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) { UpdatePreview(); OnPropertyChanged(nameof(ExportTitle)); OnSelectionChanged(); } }
    }

    public string ExportTitle => ExportRoot is { } root
        ? (ReferenceEquals(root, _root) ? L.T("exp_export_root") : L.F("exp_export_selected", root.Name))
          + (TreeExporter.IsBinary((TreeExportFormat)Format.Value) ? "\n" + L.T("exp_binary_preview") : "")
        : "";

    internal HashSet<TreeNode>? Visible { get; private set; }
    internal TreeExportOptions DisplayOptions => new() { IncludeFiles = true, SortBySize = SortBySize };
    private TreeNode? ExportRoot => Selected?.Node is { IsDirectory: true } d ? d : _root;
    private TreeNode? SelectedOrRoot => Selected?.Node ?? _root;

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
            ExcludePatterns = WildcardPattern.SplitList(Exclude),
        };
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsScanning = true;
        Status = L.T("exp_scanning");
        var progress = new Progress<int>(n => { if (IsScanning) Status = L.F("exp_scanning_n", n); });
        var watch = Stopwatch.StartNew();
        try
        {
            _root = await Task.Run(() => TreeScanner.Scan(path, options, progress, token), token);
            Selected = null;
            Visible = null;
            if (Filter.Trim().Length > 0) ApplyFilter(); else Rebuild();
            OnPropertyChanged(nameof(HasTree));
            UpdatePreview();
            Status = L.F("exp_done", _root.FolderCount, _root.FileCount, SizeFormatter.Format(_root.Size), watch.Elapsed.TotalSeconds);
            App.Settings.RememberFolder(path);
            _ = AfterScanAsync(_root, options);
            Scanned?.Invoke();
        }
        catch (OperationCanceledException) { Status = L.T("exp_cancelled"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = L.F("exp_error", ex.Message); }
        finally
        {
            IsScanning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void Rebuild()
    {
        RootNodes.Clear();
        if (_root is null) return;
        RootNodes.Add(new TreeItemViewModel(_root, this, _root.Size) { IsExpanded = true });
    }

    private void ApplyFilter()
    {
        if (_root is null) return;
        if (Filter.Trim().Length == 0)
        {
            Visible = null;
            FilterInfo = "";
            Rebuild();
            return;
        }
        var query = SearchQuery.Parse(Filter);
        var visible = new HashSet<TreeNode>(ReferenceEqualityComparer.Instance);
        int matches = 0;
        bool Visit(TreeNode node)
        {
            bool self = query.IsMatch(node.Name, node.IsDirectory, node.Size, node.LastModified, node.FullPath);
            bool any = false;
            foreach (var child in node.Children) any |= Visit(child);
            if (self) matches++;
            if (!self && !any) return false;
            visible.Add(node);
            return true;
        }
        Visit(_root);
        visible.Add(_root);
        Visible = visible;
        FilterInfo = L.F("filter_matches", matches);
        Rebuild();
        // Se despliega el camino hasta lo encontrado (unos cuantos niveles).
        void Expand(TreeItemViewModel item, int depth)
        {
            if (depth > 6) return;
            item.IsExpanded = true;
            foreach (var child in item.Children.Where(c => c.Node.IsDirectory).Take(50)) Expand(child, depth + 1);
        }
        if (RootNodes.Count > 0) Expand(RootNodes[0], 0);
    }

    private TreeExportOptions ExportOptions() => new()
    {
        Format = (TreeExportFormat)Format.Value,
        IncludeFiles = ExportFiles,
        ShowSizes = ShowSizes,
        ShowDates = ShowDates,
        ShowCounts = ShowCounts,
        MaxDepth = ExportDepth,
        SortBySize = SortBySize,
    };

    private string BuildExport() => ExportRoot is { } root ? TreeExporter.Export(root, ExportOptions()) : "";

    private void UpdatePreview()
    {
        OnPropertyChanged(nameof(ExportTitle));
        string text = BuildExport();
        Preview = text.Length <= 200_000 ? text : text[..200_000] + "\n\n" + L.T("exp_preview_cut");
    }

    private async Task SaveAsync()
    {
        if (ExportRoot is not { } root) return;
        var format = (TreeExportFormat)Format.Value;
        string ext = TreeExporter.FileExtension(format);
        var path = await Dialogs.SaveFileAsync(L.T("exp_save_title"), L.F("exp_save_name", root.Name) + ext, ext);
        if (path is null) return;
        try
        {
            TreeExporter.SaveToFile(root, ExportOptions(), path);
            Status = L.F("exp_saved", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ErrorAsync(L.F("exp_save_failed", ex.Message));
        }
    }

    public void OnLanguageChanged()
    {
        Rebuild();
        UpdatePreview();
    }
}
