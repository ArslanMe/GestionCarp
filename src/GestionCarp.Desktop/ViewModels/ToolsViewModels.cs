using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GestionCarp.Core.Common;
using GestionCarp.Core.Compare;
using GestionCarp.Core.Duplicates;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Structure;
using GestionCarp.Core.Subtitles;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>Una fila genérica de vista previa: icono de estado, elemento, destino y nota.</summary>
public sealed record PlanRow(string Icon, string Item, string Target, string Note, bool IsError = false, bool IsOk = false, string Tip = "");

/// <summary>Base común: carpeta, estado, deshacer.</summary>
public abstract class ToolViewModel : ObservableObject
{
    private string _summary = "";
    private bool _isBusy;
    protected CancellationTokenSource? Cts;

    protected ToolViewModel()
    {
        UndoCommand = new RelayCommand(async () =>
        {
            if (AppServices.History.Last is not { } last
                || !await Dialogs.ConfirmAsync(L.F("svc_undo", last.Description, last.Timestamp.ToString("g", Loc.Current.Culture)) + "?")) return;
            var result = AppServices.Undo();
            if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
            await AfterUndoAsync();
        }, () => AppServices.History.CanUndo && !IsBusy);
        CancelCommand = new RelayCommand(() => Cts?.Cancel(), () => IsBusy);
    }

    public ICommand UndoCommand { get; }
    public ICommand CancelCommand { get; }
    public string Summary { get => _summary; protected set => SetProperty(ref _summary, value); }
    public bool IsBusy { get => _isBusy; protected set { if (SetProperty(ref _isBusy, value)) RelayCommand.RefreshAll(); } }

    protected virtual Task AfterUndoAsync() => Task.CompletedTask;

    protected static string Clean(string path) => path.Trim().Trim('"');

    protected static async Task<string?> Pick(string key) => await Dialogs.PickFolderAsync(L.T(key));
}

// =====================================================================
// Subtítulos
// =====================================================================

public sealed class SubtitlesViewModel : ToolViewModel
{
    private string _folder = "";
    private bool _subfolders = true, _keepLanguage = true, _moveToVideo = true;
    private string _defaultLanguage = "";
    private Choice _mode;
    private List<string> _videos = new(), _subtitles = new();
    private List<RenamePreviewRow> _plan = new();
    private IReadOnlyList<PlanRow> _rows = Array.Empty<PlanRow>();

    public SubtitlesViewModel()
    {
        Modes = new[] { new Choice(SubtitleMatchMode.ByEpisode, "submode_episode"), new Choice(SubtitleMatchMode.ByOrder, "submode_order") };
        _mode = Modes[0];
        Summary = L.T("sub_initial");
        BrowseCommand = new RelayCommand(async () => { if (await Pick("sub_pick") is { } f) { Folder = f; Analyze(); } });
        AnalyzeCommand = new RelayCommand(Analyze, () => Folder.Trim().Length > 0);
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync(), () => _plan.Any(r => r.IsMoving));
    }

    public IReadOnlyList<Choice> Modes { get; }
    public ICommand BrowseCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand ApplyCommand { get; }

    public string Folder { get => _folder; set { if (SetProperty(ref _folder, value ?? "")) RelayCommand.RefreshAll(); } }
    public bool IncludeSubfolders { get => _subfolders; set { if (SetProperty(ref _subfolders, value)) Analyze(); } }
    public Choice Mode { get => _mode; set { if (value is not null && SetProperty(ref _mode, value)) Recompute(); } }
    public bool KeepLanguageTags { get => _keepLanguage; set { if (SetProperty(ref _keepLanguage, value)) Recompute(); } }
    public bool MoveToVideoFolder { get => _moveToVideo; set { if (SetProperty(ref _moveToVideo, value)) Recompute(); } }
    public string DefaultLanguage { get => _defaultLanguage; set { if (SetProperty(ref _defaultLanguage, value ?? "")) Recompute(); } }
    public IReadOnlyList<PlanRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    private void Analyze()
    {
        string folder = Clean(Folder);
        if (!Directory.Exists(folder)) { Summary = L.F("folder_not_exists", folder); return; }
        try
        {
            var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = IncludeSubfolders, IgnoreInaccessible = true }).ToList();
            _videos = files.Where(MediaFiles.IsVideo).ToList();
            _subtitles = files.Where(MediaFiles.IsSubtitle).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Summary = L.F("sub_read_error", ex.Message); return; }
        Recompute();
    }

    private void Recompute()
    {
        if (_videos.Count + _subtitles.Count == 0 && Rows.Count == 0) { if (Folder.Length > 0) Summary = L.T("sub_nothing"); return; }
        _plan = SubtitleMatcher.Match(_videos, _subtitles, new SubtitleMatchOptions
        {
            Mode = (SubtitleMatchMode)Mode.Value,
            KeepLanguageTags = KeepLanguageTags,
            DefaultLanguage = DefaultLanguage.Trim(),
            MoveToVideoFolder = MoveToVideoFolder,
        });
        string root = Clean(Folder);
        Rows = _plan.Select(r => new PlanRow(Icon(r), Path.GetRelativePath(root, r.SourcePath), r.IsMoving ? Path.GetRelativePath(root, r.TargetPath) : "",
            r.Message ?? r.RelatedName ?? "", r.Status == RenameStatus.Error, r.IsMoving)).ToList();
        var parts = new List<string> { L.F("sub_sum_videos", _videos.Count), L.F("sub_sum_subs", _subtitles.Count), L.F("sub_sum_ready", _plan.Count(r => r.IsMoving)) };
        int ok = _plan.Count(r => r.Status == RenameStatus.Unchanged), errors = _plan.Count(r => r.Status == RenameStatus.Error);
        if (ok > 0) parts.Add(L.F("sub_sum_ok", ok));
        if (errors > 0) parts.Add(L.F("sub_sum_errors", errors));
        Summary = string.Join(" · ", parts);
        RelayCommand.RefreshAll();
    }

    internal static string Icon(RenamePreviewRow r) => r.Status switch
    {
        RenameStatus.Ready => "✔",
        RenameStatus.Warning => "⚠",
        RenameStatus.Error => "✖",
        RenameStatus.Skipped => "–",
        _ => "=",
    };

    private async Task ApplyAsync()
    {
        var operations = RenamePlanner.ToOperations(_plan);
        if (operations.Count == 0 || !await Dialogs.ConfirmAsync(L.F("sub_confirm", operations.Count) + "\n\n" + L.T("confirm_undo_hint"))) return;
        var result = RenameExecutor.Execute(operations, L.F("sub_batch", operations.Count));
        if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
        AppServices.Record(result);
        Analyze();
    }

    protected override Task AfterUndoAsync() { if (Folder.Length > 0) Analyze(); return Task.CompletedTask; }
}

// =====================================================================
// Crear carpetas
// =====================================================================

public sealed class StructureViewModel : ToolViewModel
{
    private string _text = "", _destination = "";
    private bool _createFiles;
    private List<StructurePlanItem> _plan = new();
    private IReadOnlyList<PlanRow> _rows = Array.Empty<PlanRow>();

    public StructureViewModel()
    {
        Summary = L.T("struct_sum_empty");
        BrowseCommand = new RelayCommand(async () => { if (await Pick("struct_pick") is { } f) Destination = f; });
        ExampleCommand = new RelayCommand(() => Text = L.T("struct_example"));
        ClearCommand = new RelayCommand(() => Text = "", () => Text.Length > 0);
        CreateCommand = new RelayCommand(() => _ = CreateAsync(), () => _plan.Any(p => p.Status == StructureStatus.Create));
    }

    public ICommand BrowseCommand { get; }
    public ICommand ExampleCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand CreateCommand { get; }

    public string Text { get => _text; set { if (SetProperty(ref _text, value ?? "")) Replan(); } }
    public string Destination { get => _destination; set { if (SetProperty(ref _destination, value ?? "")) Replan(); } }
    public bool CreateFiles { get => _createFiles; set { if (SetProperty(ref _createFiles, value)) Replan(); } }
    public IReadOnlyList<PlanRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    /// <summary>Desde el Explorador: «usar como plantilla».</summary>
    public void Load(string text, string? destination)
    {
        Text = text;
        if (destination is not null) Destination = destination;
    }

    private void Replan()
    {
        var entries = StructureParser.Parse(Text);
        string destination = Clean(Destination);
        if (entries.Count == 0) { _plan = new(); Rows = Array.Empty<PlanRow>(); Summary = L.T("struct_sum_empty"); RelayCommand.RefreshAll(); return; }
        _plan = StructureBuilder.Plan(entries, destination.Length > 0 ? destination : Path.GetTempPath(), CreateFiles);
        Rows = _plan.Select(p => new PlanRow(
            p.Status switch { StructureStatus.Create => "＋", StructureStatus.Exists => "=", StructureStatus.Skipped => "–", _ => "✖" },
            new string(' ', p.Entry.Depth * 3) + (p.Entry.IsDirectory ? "📁 " : "📄 ") + p.Entry.Name, "", p.Message ?? "",
            p.Status == StructureStatus.Error, p.Status == StructureStatus.Create)).ToList();
        int folders = _plan.Count(p => p.Status == StructureStatus.Create && p.Entry.IsDirectory);
        int files = _plan.Count(p => p.Status == StructureStatus.Create && !p.Entry.IsDirectory);
        var parts = new List<string> { L.F("struct_sum", folders, files) };
        int exists = _plan.Count(p => p.Status == StructureStatus.Exists), errors = _plan.Count(p => p.Status == StructureStatus.Error);
        if (exists > 0) parts.Add(L.F("struct_sum_exists", exists));
        if (errors > 0) parts.Add(L.F("struct_sum_errors", errors));
        if (destination.Length == 0) parts.Add(L.T("struct_no_destination"));
        Summary = string.Join(" · ", parts);
        RelayCommand.RefreshAll();
    }

    private async Task CreateAsync()
    {
        string destination = Clean(Destination);
        if (destination.Length == 0) { await Dialogs.InfoAsync(L.T("struct_no_destination")); return; }
        int folders = _plan.Count(p => p.Status == StructureStatus.Create && p.Entry.IsDirectory);
        int files = _plan.Count(p => p.Status == StructureStatus.Create && !p.Entry.IsDirectory);
        if (!await Dialogs.ConfirmAsync(L.F("struct_confirm", folders, files, destination))) return;
        var result = StructureBuilder.Create(_plan, L.F("struct_batch", folders + files));
        if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
        AppServices.Record(result);
        Replan();
    }

    protected override Task AfterUndoAsync() { Replan(); return Task.CompletedTask; }
}

// =====================================================================
// Comparar carpetas
// =====================================================================

public sealed class CompareViewModel : ToolViewModel
{
    private string _left = "", _right = "";
    private Choice _mode;
    private bool _subfolders = true, _showEqual, _showDifferent = true, _showOnlyLeft = true, _showOnlyRight = true;
    private List<CompareItem> _items = new();
    private IReadOnlyList<PlanRow> _rows = Array.Empty<PlanRow>();

    public CompareViewModel()
    {
        Modes = new[]
        {
            new Choice(CompareMode.NameAndSize, "cmpmode_size"), new Choice(CompareMode.NameSizeAndDate, "cmpmode_date"), new Choice(CompareMode.Content, "cmpmode_content"),
        };
        _mode = Modes[0];
        Summary = L.T("cmp_initial");
        BrowseLeftCommand = new RelayCommand(async () => { if (await Pick("cmp_pick_a") is { } f) Left = f; });
        BrowseRightCommand = new RelayCommand(async () => { if (await Pick("cmp_pick_b") is { } f) { Right = f; await CompareAsync(); } });
        SwapCommand = new RelayCommand(() => (Left, Right) = (Right, Left));
        CompareCommand = new RelayCommand(() => _ = CompareAsync(), () => !IsBusy && Directory.Exists(Clean(Left)) && Directory.Exists(Clean(Right)));
        CopyToRightCommand = new RelayCommand(() => _ = CopyAsync(true), () => !IsBusy && _items.Any(i => i.Status == CompareStatus.OnlyInLeft));
        CopyToLeftCommand = new RelayCommand(() => _ = CopyAsync(false), () => !IsBusy && _items.Any(i => i.Status == CompareStatus.OnlyInRight));
    }

    public IReadOnlyList<Choice> Modes { get; }
    public ICommand BrowseLeftCommand { get; }
    public ICommand BrowseRightCommand { get; }
    public ICommand SwapCommand { get; }
    public ICommand CompareCommand { get; }
    public ICommand CopyToRightCommand { get; }
    public ICommand CopyToLeftCommand { get; }

    public string Left { get => _left; set { if (SetProperty(ref _left, value ?? "")) RelayCommand.RefreshAll(); } }
    public string Right { get => _right; set { if (SetProperty(ref _right, value ?? "")) RelayCommand.RefreshAll(); } }
    public Choice Mode { get => _mode; set { if (value is not null) SetProperty(ref _mode, value); } }
    public bool IncludeSubfolders { get => _subfolders; set => SetProperty(ref _subfolders, value); }
    public bool ShowEqual { get => _showEqual; set { if (SetProperty(ref _showEqual, value)) Fill(); } }
    public bool ShowDifferent { get => _showDifferent; set { if (SetProperty(ref _showDifferent, value)) Fill(); } }
    public bool ShowOnlyLeft { get => _showOnlyLeft; set { if (SetProperty(ref _showOnlyLeft, value)) Fill(); } }
    public bool ShowOnlyRight { get => _showOnlyRight; set { if (SetProperty(ref _showOnlyRight, value)) Fill(); } }
    public IReadOnlyList<PlanRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    public void AddFolder(string folder)
    {
        if (Left.Length == 0) Left = folder; else Right = folder;
    }

    public async Task CompareAsync()
    {
        string left = Clean(Left), right = Clean(Right);
        if (!Directory.Exists(left) || !Directory.Exists(right)) { Summary = L.F("folder_not_exists", Directory.Exists(left) ? right : left); return; }
        IsBusy = true;
        Cts = new CancellationTokenSource();
        var token = Cts.Token;
        var progress = new Progress<int>(n => { if (IsBusy) Summary = L.F("cmp_working_n", n); });
        try
        {
            var options = new CompareOptions { Mode = (CompareMode)Mode.Value, IncludeSubfolders = IncludeSubfolders, ExcludePatterns = new List<string> { ".git" } };
            _items = await Task.Run(() => FolderComparer.Compare(left, right, options, progress, token), token);
            Fill();
            var files = _items.Where(i => !i.IsDirectory).ToList();
            int equal = files.Count(i => i.Status == CompareStatus.Equal), different = files.Count(i => i.Status == CompareStatus.Different);
            int onlyLeft = files.Count(i => i.Status == CompareStatus.OnlyInLeft), onlyRight = files.Count(i => i.Status == CompareStatus.OnlyInRight);
            Summary = different + onlyLeft + onlyRight == 0 ? L.F("cmp_sum_identical", equal) : L.F("cmp_sum", equal, different, onlyLeft, onlyRight);
        }
        catch (OperationCanceledException) { Summary = L.T("exp_cancelled"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Summary = L.F("exp_error", ex.Message); }
        finally { IsBusy = false; Cts?.Dispose(); Cts = null; }
    }

    private bool Visible(CompareItem i) => i.Status switch
    {
        CompareStatus.Equal => ShowEqual,
        CompareStatus.OnlyInLeft => ShowOnlyLeft,
        CompareStatus.OnlyInRight => ShowOnlyRight,
        _ => ShowDifferent,
    };

    private void Fill()
    {
        Rows = _items.Where(Visible).Take(50_000).Select(i => new PlanRow(
            i.Status switch { CompareStatus.Equal => "=", CompareStatus.OnlyInLeft => "A", CompareStatus.OnlyInRight => "B", _ => "≠" },
            (i.IsDirectory ? "📁 " : "📄 ") + i.RelativePath,
            L.T(i.Status switch { CompareStatus.Equal => "cmp_status_equal", CompareStatus.OnlyInLeft => "cmp_status_only_a", CompareStatus.OnlyInRight => "cmp_status_only_b", _ => "cmp_status_different" }),
            (i.Left is { IsDirectory: false } l ? SizeFormatter.Format(l.Size) : "") + " | " + (i.Right is { IsDirectory: false } r ? SizeFormatter.Format(r.Size) : "") + (i.Detail is { } d ? "  ·  " + d : ""),
            i.Status is CompareStatus.Different or CompareStatus.TypeMismatch, i.Status == CompareStatus.Equal)).ToList();
        RelayCommand.RefreshAll();
    }

    private async Task CopyAsync(bool toRight)
    {
        var status = toRight ? CompareStatus.OnlyInLeft : CompareStatus.OnlyInRight;
        string targetRoot = Clean(toRight ? Right : Left);
        var missing = _items.Where(i => i.Status == status).ToList();
        long bytes = missing.Sum(i => (toRight ? i.Left : i.Right)!.Size);
        int files = missing.Sum(i => (toRight ? i.Left : i.Right)!.FileCount);
        if (missing.Count == 0 || !await Dialogs.ConfirmAsync(L.F("cmp_copy_confirm", files, SizeFormatter.Format(bytes), targetRoot) + "\n\n" + L.T("confirm_undo_hint"))) return;
        var pairs = missing.Select(i => ((toRight ? i.Left : i.Right)!.FullPath, Path.Combine(new[] { targetRoot }.Concat(i.RelativePath.Split('/')).ToArray()))).ToList();
        IsBusy = true;
        Cts = new CancellationTokenSource();
        var token = Cts.Token;
        var progress = new Progress<int>(n => Summary = L.F("cmp_copying", n, pairs.Count));
        try
        {
            var result = await Task.Run(() => FolderCopier.CopyMissing(pairs, L.F("cmp_batch", files, toRight ? "A → B" : "B → A"), progress, token), token);
            if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
            AppServices.Record(result);
        }
        catch (OperationCanceledException) { }
        finally { IsBusy = false; Cts?.Dispose(); Cts = null; }
        await CompareAsync();
    }

    protected override async Task AfterUndoAsync() { if (_items.Count > 0) await CompareAsync(); }
}

// =====================================================================
// Duplicados
// =====================================================================

/// <summary>Una copia dentro de un grupo de duplicados; las marcadas se mandan a la papelera.</summary>
public sealed class DuplicateRow : ObservableObject
{
    private readonly Action _changed;
    private bool _isMarked;

    public DuplicateRow(DuplicateFile file, int group, string header, Action changed)
    {
        File = file;
        Group = group;
        Header = header;
        _changed = changed;
    }

    public DuplicateFile File { get; }
    public int Group { get; }

    /// <summary>Texto del grupo (solo en la primera copia de cada grupo).</summary>
    public string Header { get; }
    public bool HasHeader => Header.Length > 0;
    public string Name => Path.GetFileName(File.Path);
    public string Folder => Path.GetDirectoryName(File.Path) ?? "";
    public string Modified => File.LastModified.ToString("g", Loc.Current.Culture);
    public bool IsMarked { get => _isMarked; set { if (SetProperty(ref _isMarked, value)) _changed(); } }
    public void SetMarked(bool value) { _isMarked = value; OnPropertyChanged(nameof(IsMarked)); }
}

public sealed class DuplicatesViewModel : ToolViewModel
{
    private long _minSizeKb = 100;
    private Choice _keep;
    private IReadOnlyList<DuplicateRow> _rows = Array.Empty<DuplicateRow>();
    private string? _selectedFolder;

    public DuplicatesViewModel()
    {
        KeepPolicies = new[] { new Choice("oldest", "keep_oldest"), new Choice("newest", "keep_newest"), new Choice("shortest", "keep_shortest") };
        _keep = KeepPolicies[0];
        Summary = L.T("dup_initial");
        AddFolderCommand = new RelayCommand(async () => { if (await Pick("dup_pick") is { } f && !Folders.Contains(f)) Folders.Add(f); RelayCommand.RefreshAll(); });
        RemoveFolderCommand = new RelayCommand(() => { if (SelectedFolder is { } f) Folders.Remove(f); RelayCommand.RefreshAll(); }, () => SelectedFolder is not null);
        SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => !IsBusy && Folders.Count > 0);
        AutoMarkCommand = new RelayCommand(AutoMark, () => Rows.Count > 0);
        UnmarkCommand = new RelayCommand(() => { foreach (var r in Rows) r.SetMarked(false); UpdateSummary(); }, () => Rows.Any(r => r.IsMarked));
        RecycleCommand = new RelayCommand(() => _ = RecycleAsync(), () => !IsBusy && Rows.Any(r => r.IsMarked));
        OpenCommand = new RelayCommand(p => { if (p is DuplicateRow r) Platform.ShowInFolder(r.File.Path); });
    }

    public ObservableCollection<string> Folders { get; } = new();
    public IReadOnlyList<Choice> KeepPolicies { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand AutoMarkCommand { get; }
    public ICommand UnmarkCommand { get; }
    public ICommand RecycleCommand { get; }
    public ICommand OpenCommand { get; }

    public string? SelectedFolder { get => _selectedFolder; set { if (SetProperty(ref _selectedFolder, value)) RelayCommand.RefreshAll(); } }
    public long MinSizeKb { get => _minSizeKb; set => SetProperty(ref _minSizeKb, Math.Max(0, value)); }
    public Choice Keep { get => _keep; set { if (value is not null && SetProperty(ref _keep, value)) AutoMark(); } }
    public IReadOnlyList<DuplicateRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    public void AddFolder(string folder) { if (!Folders.Contains(folder)) Folders.Add(folder); }

    public async Task SearchAsync()
    {
        IsBusy = true;
        Cts = new CancellationTokenSource();
        var token = Cts.Token;
        var progress = new Progress<DuplicateProgress>(p =>
            Summary = p.Total > 0 ? L.F("dup_hashing", p.Done, p.Total) : L.F("dup_scanning_n", p.Done));
        try
        {
            var groups = await Task.Run(() => DuplicateFinder.Find(Folders.ToList(), new DuplicateOptions
            {
                MinSize = Math.Max(1, MinSizeKb * 1024),
                HashCachePath = System.IO.Path.Combine(DesktopSettings.Folder, "indices", "huellas.bin"),
            }, progress, token), token);
            var rows = new List<DuplicateRow>();
            int n = 0;
            foreach (var g in groups.OrderByDescending(g => g.WastedBytes))
            {
                n++;
                bool first = true;
                foreach (var f in g.Files)
                {
                    rows.Add(new DuplicateRow(f, n, first ? L.F("dup_group", n, g.Files.Count, SizeFormatter.Format(g.Size), SizeFormatter.Format(g.WastedBytes)) : "", UpdateSummary));
                    first = false;
                }
            }
            Rows = rows;
            AutoMark();
            if (groups.Count == 0) Summary = L.T("dup_none");
        }
        catch (OperationCanceledException) { Summary = L.T("exp_cancelled"); }
        finally { IsBusy = false; Cts?.Dispose(); Cts = null; }
    }

    /// <summary>Marca todas las copias menos una por grupo (la que diga «Conservar»).</summary>
    private void AutoMark()
    {
        foreach (var group in Rows.GroupBy(r => r.Group))
        {
            var keep = (string)Keep.Value switch
            {
                "newest" => group.OrderByDescending(r => r.File.LastModified).First(),
                "shortest" => group.OrderBy(r => r.File.Path.Length).ThenBy(r => r.File.Path, NaturalStringComparer.Instance).First(),
                _ => group.OrderBy(r => r.File.LastModified).First(),
            };
            foreach (var row in group) row.SetMarked(!ReferenceEquals(row, keep));
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (Rows.Count == 0) return;
        var marked = Rows.Where(r => r.IsMarked).ToList();
        int groups = Rows.Select(r => r.Group).Distinct().Count();
        long wasted = Rows.GroupBy(r => r.Group).Sum(g => g.First().File.Size * (g.Count() - 1));
        Summary = L.F("dup_sum", groups, Rows.Count - groups, SizeFormatter.Format(wasted)) + " · " + L.F("dup_sum_marked", marked.Count, SizeFormatter.Format(marked.Sum(r => r.File.Size)));
        RelayCommand.RefreshAll();
    }

    private async Task RecycleAsync()
    {
        var marked = Rows.Where(r => r.IsMarked).ToList();
        // Nunca se borran todas las copias de un grupo.
        if (Rows.GroupBy(r => r.Group).Any(g => g.All(r => r.IsMarked))) { await Dialogs.InfoAsync(L.T("dup_keep_one")); return; }
        long bytes = marked.Sum(r => r.File.Size);
        if (!await Dialogs.ConfirmAsync(L.F("dup_confirm", marked.Count, SizeFormatter.Format(bytes)))) return;
        var removed = new HashSet<string>(TrashService.Send(marked.Select(r => r.File.Path).ToList()));
        Rows = Rows.Where(r => !removed.Contains(r.File.Path)).ToList();
        Summary = L.F("dup_done", removed.Count, SizeFormatter.Format(marked.Where(r => removed.Contains(r.File.Path)).Sum(r => r.File.Size)));
        if (removed.Count < marked.Count) await Dialogs.InfoAsync(L.F("dup_some_failed", marked.Count - removed.Count));
        RelayCommand.RefreshAll();
    }
}

// =====================================================================
// Organizar
// =====================================================================

public sealed class OrganizeViewModel : ToolViewModel
{
    private string _source = "", _filter = "", _template = "", _destination = "";
    private bool _subfolders, _sameDestination = true, _isCopy, _numberConflicts = true, _useMediaDate = true, _removeEmpty;
    private string? _preset;
    private List<string> _files = new();
    private List<OrganizeItem> _plan = new();
    private IReadOnlyList<PlanRow> _rows = Array.Empty<PlanRow>();

    public OrganizeViewModel()
    {
        Templates = Organizer.Presets.Select(Organizer.PresetTemplate).ToList();
        _template = Templates[0];
        _preset = Templates[0];
        Summary = L.T("org_initial");
        BrowseCommand = new RelayCommand(async () => { if (await Pick("org_pick") is { } f) { Source = f; await AnalyzeAsync(); } });
        BrowseDestinationCommand = new RelayCommand(async () => { if (await Pick("org_pick_dest") is { } f) { SameDestination = false; Destination = f; } });
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => !IsBusy && Source.Trim().Length > 0);
        RunCommand = new RelayCommand(() => _ = RunAsync(), () => !IsBusy && _plan.Any(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed));
    }

    public IReadOnlyList<string> Templates { get; private set; }
    public ICommand BrowseCommand { get; }
    public ICommand BrowseDestinationCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand RunCommand { get; }

    public string Source { get => _source; set { if (SetProperty(ref _source, value ?? "")) RelayCommand.RefreshAll(); } }
    public bool IncludeSubfolders { get => _subfolders; set { if (SetProperty(ref _subfolders, value) && _files.Count > 0) _ = AnalyzeAsync(); } }
    public string Filter { get => _filter; set => SetProperty(ref _filter, value ?? ""); }
    public string? Preset { get => _preset; set { if (SetProperty(ref _preset, value) && value is not null) Template = value; } }
    public string Template { get => _template; set { if (SetProperty(ref _template, value ?? "")) Replan(); } }
    public bool SameDestination { get => _sameDestination; set { if (SetProperty(ref _sameDestination, value)) Replan(); } }
    public string Destination { get => _destination; set { if (SetProperty(ref _destination, value ?? "")) Replan(); } }
    public bool IsCopy { get => _isCopy; set { if (SetProperty(ref _isCopy, value)) { OnPropertyChanged(nameof(IsMove)); Replan(); } } }
    public bool IsMove { get => !IsCopy; set => IsCopy = !value; }
    public bool NumberConflicts { get => _numberConflicts; set { if (SetProperty(ref _numberConflicts, value)) Replan(); } }
    public bool UseMediaDate { get => _useMediaDate; set { if (SetProperty(ref _useMediaDate, value)) Replan(); } }
    public bool RemoveEmpty { get => _removeEmpty; set => SetProperty(ref _removeEmpty, value); }
    public IReadOnlyList<PlanRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    private string CleanSource => Clean(Source);
    private string CleanDestination => SameDestination || Destination.Trim().Length == 0 ? CleanSource : Clean(Destination);

    public async Task AnalyzeAsync()
    {
        if (!Directory.Exists(CleanSource)) { Summary = L.F("folder_not_exists", CleanSource); return; }
        var patterns = WildcardPattern.ParseList(Filter);
        string source = CleanSource;
        _files = await Task.Run(() => Directory.EnumerateFiles(source, "*", new EnumerationOptions
        {
            RecurseSubdirectories = IncludeSubfolders,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        }).Where(f => patterns.Count == 0 || patterns.Any(p => p.IsMatch(Path.GetFileName(f)))).ToList());
        Replan();
    }

    private void Replan()
    {
        if (_files.Count == 0) { Rows = Array.Empty<PlanRow>(); if (Source.Length > 0) Summary = L.T("org_nothing"); RelayCommand.RefreshAll(); return; }
        _plan = Organizer.Plan(_files, new OrganizeOptions
        {
            Destination = CleanDestination,
            Template = Template,
            Action = IsCopy ? OrganizeAction.Copy : OrganizeAction.Move,
            NumberConflicts = NumberConflicts,
            UseMediaDate = UseMediaDate,
        });
        Rows = _plan.Select(p => new PlanRow(
            p.Status switch { OrganizeStatus.Ready => "→", OrganizeStatus.Renamed => "⚠", OrganizeStatus.InPlace => "=", OrganizeStatus.Skipped => "–", _ => "✖" },
            Path.GetRelativePath(CleanSource, p.Source), p.Status == OrganizeStatus.InPlace ? "" : p.RelativeFolder + "/" + Path.GetFileName(p.Target),
            p.Message ?? "", p.Status == OrganizeStatus.Error, p.Status is OrganizeStatus.Ready)).ToList();
        int ready = _plan.Count(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed);
        var parts = new List<string> { L.F(IsCopy ? "dorg_sum_copy" : "dorg_sum_move", ready, _plan.Select(p => p.RelativeFolder).Distinct().Count()) };
        int inPlace = _plan.Count(p => p.Status == OrganizeStatus.InPlace), renamed = _plan.Count(p => p.Status == OrganizeStatus.Renamed);
        if (inPlace > 0) parts.Add(L.F("org_sum_inplace", inPlace));
        if (renamed > 0) parts.Add(L.F("org_sum_renamed", renamed));
        Summary = string.Join(" · ", parts);
        RelayCommand.RefreshAll();
    }

    private async Task RunAsync()
    {
        int ready = _plan.Count(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed);
        if (!await Dialogs.ConfirmAsync(L.F(IsCopy ? "dorg_confirm_copy" : "dorg_confirm_move", ready, CleanDestination) + "\n\n" + L.T("confirm_undo_hint"))) return;
        IsBusy = true;
        var plan = _plan;
        var action = IsCopy ? OrganizeAction.Copy : OrganizeAction.Move;
        string source = CleanSource;
        bool removeEmpty = RemoveEmpty && !IsCopy;
        try
        {
            var result = await Task.Run(() => Organizer.Execute(plan, action, source, removeEmpty, L.F("dorg_batch", ready, Template)));
            if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
            AppServices.Record(result);
        }
        finally { IsBusy = false; }
        await AnalyzeAsync();
    }

    protected override async Task AfterUndoAsync() { if (_files.Count > 0) await AnalyzeAsync(); }

    public void OnLanguageChanged()
    {
        Templates = Organizer.Presets.Select(Organizer.PresetTemplate).ToList();
        OnPropertyChanged(nameof(Templates));
        Replan();
    }
}
