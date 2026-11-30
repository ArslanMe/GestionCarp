using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;
using GestionCarp.Desktop.Controls;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>Una barra de las estadísticas o de la leyenda.</summary>
public sealed record StatBar(string Icon, string Label, string SizeText, string Info, double Fraction, IBrush Color, string? Path = null);

/// <summary>Una fila de la lista de cambios desde una instantánea.</summary>
public sealed record ChangeRowItem(SnapshotChange Change)
{
    public string Icon => Change.Kind switch { ChangeKind.Added => "＋", ChangeKind.Removed => "−", ChangeKind.Grown => "▲", ChangeKind.Shrunk => "▼", _ => "✎" };
    public string Path => Change.RelativePath;
    public string Before => Change.Kind == ChangeKind.Added ? "" : SizeFormatter.Format(Change.OldSize);
    public string After => Change.Kind == ChangeKind.Removed ? "" : SizeFormatter.Format(Change.NewSize);
    public string Delta => Change.Delta == 0 ? "" : (Change.Delta > 0 ? "+" : "−") + SizeFormatter.Format(Math.Abs(Change.Delta));
    public IBrush Color => new SolidColorBrush(Avalonia.Media.Color.Parse(Change.Kind switch
    {
        ChangeKind.Added => "#16A34A", ChangeKind.Removed => "#DC2626", ChangeKind.Grown => "#D97706", ChangeKind.Shrunk => "#2563EB", _ => "#94A3B8",
    }));
}

public sealed record SnapshotOption(SnapshotHeader Header)
{
    public override string ToString() => L.F("chg_snapshot_label", Header.Taken.ToString("g", Loc.Current.Culture), SizeFormatter.Format(Header.TotalSize), Header.FileCount);
}

/// <summary>Estadísticas, mapa de bloques, vista previa y cambios en el tiempo del Explorador.</summary>
public sealed partial class ExplorerViewModel
{
    private static readonly SnapshotStore Snapshots = new(System.IO.Path.Combine(DesktopSettings.Folder, "instantaneas"));
    private IReadOnlyList<StatBar> _categories = Array.Empty<StatBar>(), _largest = Array.Empty<StatBar>();
    private string _statsSummary = "", _mapHover = "", _changesSummary = "";
    private TreeNode? _mapRoot;
    private TreeSnapshot? _current;
    private SnapshotOption? _selectedSnapshot;
    private IReadOnlyList<ChangeRowItem> _changes = Array.Empty<ChangeRowItem>();

    public IReadOnlyList<StatBar> Categories { get => _categories; private set => SetProperty(ref _categories, value); }
    public IReadOnlyList<StatBar> Largest { get => _largest; private set => SetProperty(ref _largest, value); }
    public string StatsSummary { get => _statsSummary; private set => SetProperty(ref _statsSummary, value); }
    public string? PreviewPath => Selected?.Node.FullPath;

    public TreeNode? MapRoot { get => _mapRoot; set { if (SetProperty(ref _mapRoot, value)) OnPropertyChanged(nameof(MapTitle)); } }
    public string MapTitle => MapRoot is { } m ? m.Name + " · " + SizeFormatter.Format(m.Size) : "";
    public string MapHover { get => _mapHover; private set => SetProperty(ref _mapHover, value); }

    public ObservableCollection<SnapshotOption> SnapshotList { get; } = new();
    public SnapshotOption? SelectedSnapshot { get => _selectedSnapshot; set { if (SetProperty(ref _selectedSnapshot, value)) _ = CompareAsync(); } }
    public IReadOnlyList<ChangeRowItem> Changes { get => _changes; private set => SetProperty(ref _changes, value); }
    public string ChangesSummary { get => _changesSummary; private set => SetProperty(ref _changesSummary, value); }
    public bool AutoSnapshots { get => App.Settings.AutoSnapshots; set { App.Settings.AutoSnapshots = value; App.Settings.Save(); OnPropertyChanged(); } }

    public ICommand MapUpCommand => new RelayCommand(() => MapRoot = Parent(MapRoot) ?? _root);
    public ICommand MapResetCommand => new RelayCommand(() => MapRoot = _root);
    public ICommand OpenPathCommand => new RelayCommand(p => { if (p is string s) Platform.ShowInFolder(s); });

    private TreeNode? Parent(TreeNode? node)
        => _root is null || node is null ? null : TreeNodePaths.PathTo(_root, node) is { Count: > 1 } path ? path[^2] : _root;

    /// <summary>Al cambiar la selección del árbol: estadísticas, mapa y vista previa de lo elegido.</summary>
    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(PreviewPath));
        if (Selected?.Node is { IsDirectory: true } dir) MapRoot = dir;
        UpdateStatistics();
    }

    private void UpdateStatistics()
    {
        var root = Selected?.Node is { IsDirectory: true } d ? d : _root;
        if (root is null) { Categories = Array.Empty<StatBar>(); Largest = Array.Empty<StatBar>(); StatsSummary = ""; return; }
        var stats = TreeStatistics.Compute(root, top: 25);
        Categories = stats.Categories.Select(c =>
        {
            double f = stats.TotalSize > 0 ? (double)c.Size / stats.TotalSize : 0;
            return new StatBar(CategoryIcon(c.Category), L.T(CategoryKey(c.Category)), SizeFormatter.Format(c.Size), L.F("stats_files_pct", c.Count, f * 100), f, new SolidColorBrush(TreemapControl.Colors[c.Category]));
        }).ToList();
        long biggest = stats.LargestFiles.Count > 0 ? stats.LargestFiles[0].Size : 0;
        Largest = stats.LargestFiles.Select(f => new StatBar(CategoryIcon(MediaFiles.Categorize(f.Name)), f.Name, SizeFormatter.Format(f.Size),
            System.IO.Path.GetRelativePath(root.FullPath, System.IO.Path.GetDirectoryName(f.FullPath) ?? root.FullPath) is "." ? "" : System.IO.Path.GetRelativePath(root.FullPath, System.IO.Path.GetDirectoryName(f.FullPath)!),
            biggest > 0 ? (double)f.Size / biggest : 0, new SolidColorBrush(TreemapControl.Colors[MediaFiles.Categorize(f.Name)]), f.FullPath)).ToList();
        StatsSummary = stats.Categories.Count == 0 ? L.T("stats_no_files") : L.F("stats_title", root.Name) + " · " + L.F("stats_summary", stats.TotalFiles, SizeFormatter.Format(stats.TotalSize));
    }

    private static string CategoryKey(FileCategory c) => c switch
    {
        FileCategory.Video => "cat_video", FileCategory.Audio => "cat_audio", FileCategory.Image => "cat_image", FileCategory.Subtitle => "cat_subtitle",
        FileCategory.Document => "cat_document", FileCategory.Archive => "cat_archive", FileCategory.Program => "cat_program", _ => "cat_other",
    };

    private static string CategoryIcon(FileCategory c) => c switch
    {
        FileCategory.Video => "🎬", FileCategory.Audio => "🎵", FileCategory.Image => "🖼", FileCategory.Subtitle => "💬",
        FileCategory.Document => "📄", FileCategory.Archive => "📦", FileCategory.Program => "⚙", _ => "📎",
    };

    public void OnMapHover(TreeNode? node)
        => MapHover = node is null || MapRoot is not { Size: > 0 } m ? "" : L.F("map_hover", node.Name, SizeFormatter.Format(node.Size), 100.0 * node.Size / m.Size);

    /// <summary>Clic en un bloque: se selecciona en el árbol (desplegando el camino).</summary>
    public void OnMapClicked(TreeNode node)
    {
        if (_root is null || RootNodes.Count == 0 || TreeNodePaths.PathTo(_root, node) is not { } path) return;
        var current = RootNodes[0];
        for (int i = 1; i < path.Count; i++)
        {
            current.IsExpanded = true;
            var next = current.Children.FirstOrDefault(c => ReferenceEquals(c.Node, path[i]));
            if (next is null) break;
            current = next;
        }
        var keep = MapRoot;
        Selected = current;
        MapRoot = keep;
    }

    /// <summary>Doble clic: el mapa se acerca a la carpeta del bloque.</summary>
    public void OnMapDoubleClicked(TreeNode node)
    {
        if (MapRoot is null || TreeNodePaths.PathTo(MapRoot, node) is not { Count: > 1 } path || !path[1].IsDirectory) return;
        MapRoot = path[1];
    }

    // ---------- Cambios en el tiempo ----------

    private async Task AfterScanAsync(TreeNode root, TreeScanOptions options)
    {
        MapRoot = root;
        UpdateStatistics();
        var taken = DateTime.Now;
        taken = taken.AddTicks(-(taken.Ticks % TimeSpan.TicksPerSecond));
        bool auto = AutoSnapshots;
        try
        {
            _current = await Task.Run(() =>
            {
                var snap = TreeSnapshot.FromTree(root, options.IncludeFiles, options.MaxDepth, taken);
                if (auto) Snapshots.SaveIfChanged(snap);
                return snap;
            });
            var headers = await Task.Run(() => Snapshots.List(root.FullPath));
            headers.RemoveAll(h => h.Taken >= taken);
            SnapshotList.Clear();
            foreach (var h in headers) SnapshotList.Add(new SnapshotOption(h));
            _selectedSnapshot = null;
            SelectedSnapshot = SnapshotList.FirstOrDefault();
            if (SelectedSnapshot is null) { Changes = Array.Empty<ChangeRowItem>(); ChangesSummary = L.T(auto ? "chg_first_time" : "chg_no_snapshots"); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ChangesSummary = ex.Message; }
    }

    private async Task CompareAsync()
    {
        if (SelectedSnapshot?.Header.FilePath is not { } file || _current is not { } current) return;
        ChangesSummary = L.T("chg_comparing");
        try
        {
            var (older, changes) = await Task.Run(() => { var o = TreeSnapshot.Load(file); return (o, SnapshotDiff.Compare(o, current)); });
            var s = SnapshotDiff.Summarize(changes, older, current);
            string date = older.Header.Taken.ToString("g", Loc.Current.Culture);
            ChangesSummary = changes.Count == 0 ? L.F("chg_none", date)
                : L.F("chg_summary", date, s.Added, SizeFormatter.Format(s.AddedBytes), s.Removed, SizeFormatter.Format(s.RemovedBytes), s.Changed,
                      (s.NetDelta >= 0 ? "+" : "−") + SizeFormatter.Format(Math.Abs(s.NetDelta)));
            Changes = changes.Where(c => !c.IsDirectory).Take(20_000).Select(c => new ChangeRowItem(c)).ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { ChangesSummary = L.F("chg_load_failed", ex.Message); }
    }
}
