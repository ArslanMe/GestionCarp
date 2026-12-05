using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using GestionCarp.Core.Backup;
using GestionCarp.Core.Cleanup;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Tree;
using GestionCarp.Core.Security;
using GestionCarp.Core.Watch;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

// =====================================================================
// Limpiar
// =====================================================================

public sealed class CleanupItemRow : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public CleanupItemRow(CleanupItem item, string root, Action changed)
    {
        Item = item;
        _changed = changed;
        _isChecked = item.Recommended;
        string folder = Path.GetRelativePath(root, Path.GetDirectoryName(item.Path) ?? root);
        Folder = folder == "." ? "" : folder;
    }

    public CleanupItem Item { get; }
    public string Name => (Item.IsDirectory ? "📁 " : "📄 ") + Path.GetFileName(Item.Path);
    public string Folder { get; }
    public string SizeText => Item.IsDirectory ? "" : SizeFormatter.Format(Item.Size);
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) _changed(); } }
    public void SetChecked(bool value) { _isChecked = value; OnPropertyChanged(nameof(IsChecked)); }
}

public sealed class CleanupGroup : ObservableObject
{
    public CleanupGroup(CleanupKind kind, List<CleanupItemRow> items)
    {
        Kind = kind;
        Items = new ObservableCollection<CleanupItemRow>(items);
    }

    public CleanupKind Kind { get; }
    public ObservableCollection<CleanupItemRow> Items { get; }

    private (string Icon, string Title, string Description) Look => Kind switch
    {
        CleanupKind.Duplicates => ("👯", "clean_k_dups", "clean_kd_dups"),
        CleanupKind.Temporary => ("🗑", "clean_k_temp", "clean_kd_temp"),
        CleanupKind.PartialDownloads => ("⏳", "clean_k_partial", "clean_kd_partial"),
        CleanupKind.Extracted => ("📦", "clean_k_extracted", "clean_kd_extracted"),
        CleanupKind.Installers => ("💿", "clean_k_installers", "clean_kd_installers"),
        CleanupKind.OldLarge => ("🐘", "clean_k_old", "clean_kd_old"),
        _ => ("📂", "clean_k_empty", "clean_kd_empty"),
    };

    public string Icon => Look.Icon;
    public string Title => L.T(Look.Title);
    public string Description => L.T(Look.Description);
    public string Info => L.F("clean_group_info", Items.Count, SizeFormatter.Format(Items.Sum(i => i.Item.Size)), Items.Count(i => i.IsChecked));
    public void Refresh() { OnPropertyChanged(nameof(Info)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Description)); }
}

public sealed class CleanupViewModel : ToolViewModel
{
    private string _folder = "";
    private bool _findDuplicates = true;
    private int _largeMinMb = 500, _oldMonths = 12;
    private CleanupGroup? _selectedGroup;

    public CleanupViewModel()
    {
        Summary = L.T("clean_status_initial");
        BrowseCommand = new RelayCommand(async () => { if (await Pick("clean_pick") is { } f) Start(f); });
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => !IsBusy && Folder.Trim().Length > 0);
        CheckAllCommand = new RelayCommand(() => SetGroup(true), () => SelectedGroup is not null);
        UncheckAllCommand = new RelayCommand(() => SetGroup(false), () => SelectedGroup is not null);
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => !IsBusy && Checked.Any());
        OpenCommand = new RelayCommand(p => { if (p is CleanupItemRow r) Platform.ShowInFolder(r.Item.Path); });
    }

    public ObservableCollection<CleanupGroup> Groups { get; } = new();
    public ICommand BrowseCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand UncheckAllCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenCommand { get; }

    public string Folder { get => _folder; set { if (SetProperty(ref _folder, value ?? "")) RelayCommand.RefreshAll(); } }
    public bool FindDuplicates { get => _findDuplicates; set => SetProperty(ref _findDuplicates, value); }
    public int LargeMinMb { get => _largeMinMb; set => SetProperty(ref _largeMinMb, Math.Max(1, value)); }
    public int OldMonths { get => _oldMonths; set => SetProperty(ref _oldMonths, Math.Max(1, value)); }
    public CleanupGroup? SelectedGroup { get => _selectedGroup; set { if (SetProperty(ref _selectedGroup, value)) { SelectedItem = value?.Items.FirstOrDefault(); RelayCommand.RefreshAll(); } } }

    private CleanupItemRow? _selectedItem;
    public CleanupItemRow? SelectedItem { get => _selectedItem; set => SetProperty(ref _selectedItem, value); }
    public bool HasGroups => Groups.Count > 0;
    private IEnumerable<CleanupItemRow> Checked => Groups.SelectMany(g => g.Items).Where(i => i.IsChecked);

    public string SelectionText
    {
        get
        {
            var marked = Checked.ToList();
            return marked.Count == 0 ? L.T("clean_none_checked") : L.F("clean_checked", marked.Count, SizeFormatter.Format(marked.Sum(i => i.Item.Size)));
        }
    }

    public Task AnalyzeAsyncFor(string folder)
    {
        Folder = folder;
        return AnalyzeAsync();
    }

    public void Start(string folder)
    {
        Folder = folder;
        _ = AnalyzeAsync();
    }

    private void Changed()
    {
        foreach (var g in Groups) g.Refresh();
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasGroups));
        RelayCommand.RefreshAll();
    }

    public async Task AnalyzeAsync()
    {
        string folder = Clean(Folder);
        if (!Directory.Exists(folder)) { Summary = L.F("folder_not_exists", folder); return; }
        IsBusy = true;
        Cts = new CancellationTokenSource();
        var token = Cts.Token;
        Groups.Clear();
        Changed();
        var options = new CleanupOptions { FindDuplicates = FindDuplicates, LargeFileMin = LargeMinMb * 1024L * 1024, OldDays = OldMonths * 30 };
        var progress = new Progress<string>(t => { if (IsBusy) Summary = t; });
        var scan = new Progress<int>(n => { if (IsBusy) Summary = L.F("exp_scanning_n", n); });
        var watch = Stopwatch.StartNew();
        try
        {
            var items = await Task.Run(() =>
            {
                var root = TreeScanner.Scan(folder, new TreeScanOptions { IncludeFiles = true, IncludeHidden = true, ExcludePatterns = new List<string> { ".Trash-*", "lost+found" } }, scan, token);
                return CleanupAdvisor.Analyze(root, options, DateTime.Now, progress, token);
            }, token);
            foreach (var g in items.GroupBy(i => i.Kind).OrderBy(g => g.Key))
                Groups.Add(new CleanupGroup(g.Key, g.Select(i => new CleanupItemRow(i, folder, Changed)).ToList()));
            SelectedGroup = Groups.FirstOrDefault();
            Summary = items.Count == 0 ? L.F("clean_done_none", watch.Elapsed.TotalSeconds) : L.F("clean_done", items.Count, SizeFormatter.Format(items.Sum(i => i.Size)), watch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) { Summary = L.T("exp_cancelled"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Summary = L.F("exp_error", ex.Message); }
        finally { IsBusy = false; Cts?.Dispose(); Cts = null; Changed(); }
    }

    private void SetGroup(bool value)
    {
        if (SelectedGroup is null) return;
        foreach (var item in SelectedGroup.Items) item.SetChecked(value);
        Changed();
    }

    private async Task DeleteAsync()
    {
        var marked = Checked.ToList();
        if (!await Dialogs.ConfirmAsync(L.F("clean_confirm", marked.Count, SizeFormatter.Format(marked.Sum(i => i.Item.Size))))) return;
        // Las carpetas «vacías» se comprueban otra vez justo antes.
        var paths = marked.Where(i => !i.Item.IsDirectory || !Directory.EnumerateFiles(i.Item.Path, "*", SearchOption.AllDirectories).Any())
            .Select(i => i.Item.Path).ToList();
        var removed = new HashSet<string>(TrashService.Send(paths));
        foreach (var g in Groups.ToList())
        {
            foreach (var row in g.Items.Where(r => removed.Contains(r.Item.Path)).ToList()) g.Items.Remove(row);
            if (g.Items.Count == 0) Groups.Remove(g);
        }
        if (SelectedGroup is null || !Groups.Contains(SelectedGroup)) SelectedGroup = Groups.FirstOrDefault();
        Summary = L.F("clean_freed", removed.Count, SizeFormatter.Format(marked.Where(i => removed.Contains(i.Item.Path)).Sum(i => i.Item.Size)));
        Changed();
        if (removed.Count < marked.Count) await Dialogs.InfoAsync(L.F("clean_some_failed", marked.Count - removed.Count));
    }

    public void OnLanguageChanged() => Changed();
}

// =====================================================================
// Copias de seguridad
// =====================================================================

public sealed record LogEntry(DateTime Time, string Who, string Text, bool IsError)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}

public sealed class BackupJobRow : ObservableObject
{
    private readonly Action _save;
    private string? _target;

    public BackupJobRow(BackupJob job, Action save)
    {
        Job = job;
        _save = save;
    }

    public BackupJob Job { get; }
    private void Change(Action apply, string name) { apply(); OnPropertyChanged(name); Refresh(); _save(); }
    public string Name { get => Job.Name; set => Change(() => Job.Name = value ?? "", nameof(Name)); }
    public bool Enabled { get => Job.Enabled; set => Change(() => Job.Enabled = value, nameof(Enabled)); }
    public string Source { get => Job.Source; set => Change(() => Job.Source = (value ?? "").Trim(), nameof(Source)); }
    public bool RunOnConnect { get => Job.RunOnConnect; set => Change(() => Job.RunOnConnect = value, nameof(RunOnConnect)); }
    public bool MirrorDeletes { get => Job.MirrorDeletes; set => Change(() => Job.MirrorDeletes = value, nameof(MirrorDeletes)); }
    public string Excludes { get => Job.Excludes; set => Change(() => Job.Excludes = value ?? "", nameof(Excludes)); }
    public string? TargetPath => _target;
    public bool IsConnected => _target is not null;
    public string StateIcon => !Enabled ? "⏸" : IsConnected ? "🟢" : "⚪";
    public string StateText => L.T(IsConnected ? "bk_disk_connected" : "bk_disk_missing");
    public string TargetDisplay => $"«{(Job.TargetLabel.Length > 0 ? Job.TargetLabel : L.T("bk_no_label"))}» ({SizeFormatter.Format(Job.TargetDiskSize)}) /{Job.TargetFolder}" + (_target is null ? "" : " → " + _target);
    public string LastText => Job.LastRun is { } d ? L.F("bk_last", d.ToString("g", Loc.Current.Culture), Job.LastResult ?? "") : L.T("bk_never");
    public void SetTarget(string? path) { if (_target == path) return; _target = path; Refresh(); }
    public void Refresh()
    {
        foreach (var n in new[] { nameof(TargetPath), nameof(IsConnected), nameof(StateIcon), nameof(StateText), nameof(TargetDisplay), nameof(LastText) }) OnPropertyChanged(n);
    }
}

public sealed class BackupViewModel : ToolViewModel
{
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Queue<BackupJob> _queue = new();
    private HashSet<string> _known = new();
    private BackupJobRow? _selected;
    private double _progress;

    public BackupViewModel()
    {
        foreach (var job in App.Settings.BackupJobs) Jobs.Add(new BackupJobRow(job, Save));
        Selected = Jobs.FirstOrDefault();
        AddCommand = new RelayCommand(() => _ = AddAsync(), () => !IsBusy);
        RemoveCommand = new RelayCommand(async () =>
        {
            if (Selected is not { } job || !await Dialogs.ConfirmAsync(L.F("bk_remove_confirm", job.Name))) return;
            Jobs.Remove(job);
            Selected = Jobs.FirstOrDefault();
            Save();
        }, () => Selected is not null && !IsBusy);
        ChangeTargetCommand = new RelayCommand(async () => { if (Selected is { } j && await PickTargetAsync(j.Job)) { Save(); } }, () => Selected is not null);
        RunCommand = new RelayCommand(() => { if (Selected is { } s) Enqueue(s.Job); }, () => Selected is { IsConnected: true } && !IsBusy);
        OpenTargetCommand = new RelayCommand(() => { if (Selected?.TargetPath is { } t) { Directory.CreateDirectory(t); Platform.Open(t); } }, () => Selected is { IsConnected: true });
        _poll.Tick += (_, _) => Poll();
        _known = DesktopDrives.List().Select(d => d.Root).ToHashSet();
        Refresh();
        _poll.Start();
    }

    public ObservableCollection<BackupJobRow> Jobs { get; } = new();
    public ObservableCollection<LogEntry> Log { get; } = new();
    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ChangeTargetCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand OpenTargetCommand { get; }

    public BackupJobRow? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) { OnPropertyChanged(nameof(HasSelection)); RelayCommand.RefreshAll(); } } }
    public bool HasSelection => Selected is not null;
    public bool HasJobs => Jobs.Count > 0;
    public bool HasAutomaticJobs => Jobs.Any(j => j.Job.Enabled && j.Job.RunOnConnect);
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }

    private static List<(string Root, string Label, long Size)> Drives() => DesktopDrives.List().Select(d => (d.Root, d.Label, d.Total)).ToList();

    private void Save()
    {
        App.Settings.BackupJobs = Jobs.Select(j => j.Job).ToList();
        App.Settings.Save();
        Refresh();
        OnPropertyChanged(nameof(HasJobs));
    }

    private void Refresh()
    {
        var drives = Drives();
        foreach (var j in Jobs) j.SetTarget(BackupEngine.ResolveTarget(j.Job, drives));
        RelayCommand.RefreshAll();
    }

    /// <summary>Si aparece el disco de una copia automática, se copia.</summary>
    private void Poll()
    {
        var drives = Drives();
        var now = drives.Select(d => d.Root).ToHashSet();
        var added = drives.Where(d => !_known.Contains(d.Root)).ToList();
        bool changed = added.Count > 0 || _known.Any(r => !now.Contains(r));
        _known = now;
        if (!changed) return;
        Refresh();
        foreach (var j in Jobs.Where(j => j.Job.Enabled && j.Job.RunOnConnect))
            if (BackupEngine.ResolveTarget(j.Job, added) is not null)
            {
                AddLog(j.Name, L.F("bk_connected", j.TargetDisplay), false);
                Enqueue(j.Job);
            }
    }

    private void Enqueue(BackupJob job)
    {
        if (_queue.Any(q => q.Id == job.Id)) return;
        _queue.Enqueue(job);
        if (!IsBusy) _ = RunQueueAsync();
    }

    private async Task RunQueueAsync()
    {
        while (_queue.Count > 0) await RunAsync(_queue.Dequeue());
    }

    private async Task RunAsync(BackupJob job)
    {
        var row = Jobs.FirstOrDefault(j => j.Job.Id == job.Id);
        string? target = BackupEngine.ResolveTarget(job, Drives());
        if (row is null || target is null || !Directory.Exists(job.Source)) return;
        IsBusy = true;
        Cts = new CancellationTokenSource();
        var token = Cts.Token;
        Summary = L.F("bk_planning", job.Name);
        var watch = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<BackupProgress>(p =>
            {
                Progress = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.FilesTotal > 0 ? (double)p.FilesDone / p.FilesTotal : 1;
                Summary = L.F("bk_progress", job.Name, p.FilesDone, p.FilesTotal, SizeFormatter.Format(p.BytesDone), SizeFormatter.Format(p.BytesTotal), p.Current);
            });
            var (plan, result) = await Task.Run(() =>
            {
                var plan = BackupEngine.Plan(job.Source, target, job.Excludes, job.MirrorDeletes, token);
                return (plan, BackupEngine.Execute(plan, job.Source, target, DateTime.Now, progress, token));
            }, token);
            string text = plan.IsEmpty ? L.F("bk_nothing", plan.Unchanged)
                : L.F("bk_done", result.Copied, result.Updated, result.Archived, SizeFormatter.Format(result.Bytes), watch.Elapsed.TotalSeconds);
            if (result.Cancelled) text = L.T("bk_cancelled") + " · " + text;
            if (result.Failed.Count > 0) text += " · " + L.F("bk_failed", result.Failed.Count);
            job.LastRun = DateTime.Now;
            job.LastResult = text;
            AddLog(job.Name, text, result.Failed.Count > 0);
            Summary = text;
            if (App.Settings.Notify && Dialogs.Owner is { IsVisible: false }) DesktopIntegration.Notify("GestionCarp", job.Name + ": " + text);
        }
        catch (OperationCanceledException) { AddLog(job.Name, L.T("bk_cancelled"), false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog(job.Name, L.F("exp_error", ex.Message), true); }
        finally { IsBusy = false; Progress = 0; Cts?.Dispose(); Cts = null; App.Settings.Save(); row.Refresh(); }
    }

    private void AddLog(string who, string text, bool error)
    {
        Log.Insert(0, new LogEntry(DateTime.Now, who, text, error));
        while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
    }

    private async Task AddAsync()
    {
        var source = await Pick("bk_pick_source");
        if (source is null) return;
        var job = new BackupJob { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source)), Source = source };
        if (!await PickTargetAsync(job)) return;
        var row = new BackupJobRow(job, Save);
        Jobs.Add(row);
        Selected = row;
        Save();
    }

    /// <summary>Elige la carpeta del disco y recuerda el disco (nombre y tamaño) para reconocerlo después.</summary>
    private static async Task<bool> PickTargetAsync(BackupJob job)
    {
        var folder = await Pick("bk_pick_target");
        if (folder is null) return false;
        if (folder.StartsWith(Path.TrimEndingDirectorySeparator(job.Source) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || folder == job.Source)
        {
            await Dialogs.ErrorAsync(L.T("bk_inside_source"));
            return false;
        }
        // El disco que contiene la carpeta: el punto de montaje más largo que sea prefijo de la ruta.
        var drive = DesktopDrives.List().Where(d => folder.StartsWith(d.Root, StringComparison.Ordinal)).OrderByDescending(d => d.Root.Length).FirstOrDefault();
        if (drive is null) { await Dialogs.ErrorAsync(L.F("folder_not_exists", folder)); return false; }
        var sourceDrive = DesktopDrives.List().Where(d => job.Source.StartsWith(d.Root, StringComparison.Ordinal)).OrderByDescending(d => d.Root.Length).FirstOrDefault();
        if (sourceDrive?.Root == drive.Root && !await Dialogs.ConfirmAsync(L.T("bk_same_disk"))) return false;
        job.TargetLabel = drive.Label;
        job.TargetDiskSize = drive.Total;
        job.TargetFolder = Path.GetRelativePath(drive.Root, folder) is "." ? "" : Path.GetRelativePath(drive.Root, folder);
        return true;
    }

    public void OnLanguageChanged() { foreach (var j in Jobs) j.Refresh(); }
}

// =====================================================================
// Vigilar carpetas
// =====================================================================

public sealed class WatchRuleRow : ObservableObject
{
    private readonly Action _save;
    private bool _isWatching;

    public WatchRuleRow(WatchRule rule, Action save)
    {
        Rule = rule;
        _save = save;
    }

    public WatchRule Rule { get; }
    private void Change(Action apply, string name) { apply(); OnPropertyChanged(name); OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(StateIcon)); _save(); }
    public string Name { get => Rule.Name; set => Change(() => Rule.Name = value ?? "", nameof(Name)); }
    public bool Enabled { get => Rule.Enabled; set => Change(() => Rule.Enabled = value, nameof(Enabled)); }
    public string Folder { get => Rule.Folder; set => Change(() => Rule.Folder = (value ?? "").Trim(), nameof(Folder)); }
    public bool IncludeSubfolders { get => Rule.IncludeSubfolders; set => Change(() => Rule.IncludeSubfolders = value, nameof(IncludeSubfolders)); }
    public string Patterns { get => Rule.Patterns; set => Change(() => Rule.Patterns = value ?? "", nameof(Patterns)); }
    public int DelaySeconds { get => Rule.DelaySeconds; set => Change(() => Rule.DelaySeconds = Math.Clamp(value, 2, 3600), nameof(DelaySeconds)); }
    public string RenamePreset { get => Rule.RenamePreset; set => Change(() => Rule.RenamePreset = value ?? "", nameof(RenamePreset)); }
    public bool Organize { get => Rule.Organize; set => Change(() => Rule.Organize = value, nameof(Organize)); }
    public string Template { get => Rule.Template; set => Change(() => Rule.Template = value ?? "", nameof(Template)); }
    public string Destination { get => Rule.Destination; set => Change(() => Rule.Destination = (value ?? "").Trim(), nameof(Destination)); }
    public bool IsCopy { get => Rule.OrganizeAction == OrganizeAction.Copy; set { Change(() => Rule.OrganizeAction = value ? OrganizeAction.Copy : OrganizeAction.Move, nameof(IsCopy)); OnPropertyChanged(nameof(IsMove)); } }
    public bool IsMove { get => !IsCopy; set => IsCopy = !value; }
    public bool ScanWithAntivirus { get => Rule.ScanWithAntivirus; set => Change(() => Rule.ScanWithAntivirus = value, nameof(ScanWithAntivirus)); }
    public bool AntivirusQuarantine { get => Rule.AntivirusQuarantine; set => Change(() => Rule.AntivirusQuarantine = value, nameof(AntivirusQuarantine)); }
    public bool CleanupEnabled { get => Rule.CleanupEnabled; set => Change(() => Rule.CleanupEnabled = value, nameof(CleanupEnabled)); }
    public int CleanupDays { get => Rule.CleanupDays; set => Change(() => Rule.CleanupDays = Math.Clamp(value, 1, 3650), nameof(CleanupDays)); }
    public bool CleanupToTrash { get => Rule.CleanupToRecycleBin; set => Change(() => Rule.CleanupToRecycleBin = value, nameof(CleanupToTrash)); }
    public void Refresh() { OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(StateIcon)); }

    public bool IsWatching { get => _isWatching; set { if (SetProperty(ref _isWatching, value)) OnPropertyChanged(nameof(StateIcon)); } }
    public string StateIcon => !Enabled ? "⏸" : IsWatching || (Rule.CleanupEnabled && Directory.Exists(Rule.Folder)) ? "🟢" : "⚠";

    public string Summary
    {
        get
        {
            if (!Rule.HasAction && !Rule.CleanupEnabled) return L.T("watch_sum_nothing");
            var parts = new List<string>();
            if (Rule.CleanupEnabled) parts.Add(L.F(Rule.CleanupToRecycleBin ? "watch_sum_clean_bin" : "watch_sum_clean", Rule.CleanupDays));
            if (Rule.ScanWithAntivirus && Rule.HasAction) parts.Add(L.T("av_sum"));
            if (Rule.RenamePreset.Length > 0) parts.Add(L.F("watch_sum_rename", Rule.RenamePreset));
            if (Rule.Organize) parts.Add(L.F(IsCopy ? "watch_sum_copy" : "watch_sum_move", Rule.Template));
            if (!Directory.Exists(Rule.Folder)) parts.Add(L.T("watch_sum_missing"));
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Pestaña «Vigilar»: lo que llega a una carpeta se renombra y/o se organiza solo (mientras la app está abierta).</summary>
public sealed class WatchViewModel : ToolViewModel
{
    private sealed class Watched
    {
        public required WatchRule Rule { get; init; }
        public required FileSystemWatcher Watcher { get; init; }
        public required ArrivalTracker Tracker { get; init; }
    }

    private readonly List<Watched> _watched = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private WatchRuleRow? _selected;
    private IReadOnlyList<string> _presetNames = Array.Empty<string>();
    private bool _paused;
    private int _ticks;

    public WatchViewModel()
    {
        foreach (var rule in App.Settings.WatchRules) Rules.Add(new WatchRuleRow(rule, Save));
        Selected = Rules.FirstOrDefault();
        Templates = Organizer.Presets.Select(Organizer.PresetTemplate).ToList();
        AddCommand = new RelayCommand(async () =>
        {
            var folder = await Pick("watch_pick_folder");
            if (folder is null) return;
            var row = new WatchRuleRow(new WatchRule { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), Folder = folder }, Save);
            Rules.Add(row);
            Selected = row;
            Save();
        });
        RemoveCommand = new RelayCommand(async () =>
        {
            if (Selected is not { } r || !await Dialogs.ConfirmAsync(L.F("watch_remove_confirm", r.Name))) return;
            Rules.Remove(r);
            Selected = Rules.FirstOrDefault();
            Save();
        }, () => Selected is not null);
        ProcessNowCommand = new RelayCommand(async () =>
        {
            if (Selected is not { } r) return;
            var files = WatchProcessor.ExistingFiles(r.Rule);
            if (files.Count == 0) { await Dialogs.InfoAsync(L.T("watch_nothing_now")); return; }
            if (await Dialogs.ConfirmAsync(L.F("watch_process_confirm", files.Count, r.Name))) await ProcessAsync(r.Rule, files, null);
        }, () => Selected is { Rule.HasAction: true } && !IsBusy);
        CheckCleanupCommand = new RelayCommand(() => { if (Selected is { } r) _ = CheckCleanupAsync(r.Rule, true); }, () => Selected is { CleanupEnabled: true } && !IsBusy);
        ClearLogCommand = new RelayCommand(() => Log.Clear());
        ChooseAntivirusCommand = new RelayCommand(async () =>
        {
            var folder = await Pick("av_pick_folder");
            if (folder is null) return;
            if (!AntivirusClient.LooksInstalled(folder)) { await Dialogs.ErrorAsync(L.T("av_bad_folder")); return; }
            App.Settings.AntivirusFolder = folder;
            App.Settings.Save();
            await RefreshAntivirusAsync();
        });
        _timer.Tick += (_, _) => Tick();
        RefreshPresets();
        Apply();
        _ = RefreshAntivirusAsync();
    }

    private string _antivirusStatus = "";
    private bool _antivirusAvailable;

    /// <summary>mi-antivirus, si está instalado y responde.</summary>
    public AntivirusClient? Antivirus { get; private set; }

    public ICommand ChooseAntivirusCommand { get; }
    public bool AntivirusAvailable { get => _antivirusAvailable; private set => SetProperty(ref _antivirusAvailable, value); }
    public string AntivirusStatus { get => _antivirusStatus; private set => SetProperty(ref _antivirusStatus, value); }

    private async Task RefreshAntivirusAsync()
    {
        AntivirusStatus = L.T("av_checking");
        var folder = AntivirusClient.Locate(App.Settings.AntivirusFolder);
        var client = folder is null ? null : new AntivirusClient(folder);
        var info = client is null ? null : await client.ProbeAsync();
        Antivirus = info is null ? null : client;
        AntivirusAvailable = info is not null;
        AntivirusStatus = info is not null ? L.F("av_ready", info.Name, info.Version)
            : folder is null ? L.T("av_not_found") : L.T("av_not_responding");
    }

    public ObservableCollection<WatchRuleRow> Rules { get; } = new();
    public ObservableCollection<LogEntry> Log { get; } = new();
    public IReadOnlyList<string> Templates { get; }
    public IReadOnlyList<string> PresetNames { get => _presetNames; private set => SetProperty(ref _presetNames, value); }
    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ProcessNowCommand { get; }
    public ICommand CheckCleanupCommand { get; }
    public ICommand ClearLogCommand { get; }

    public WatchRuleRow? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) { OnPropertyChanged(nameof(HasSelection)); RelayCommand.RefreshAll(); } } }
    public bool HasSelection => Selected is not null;
    public bool HasRules => Rules.Count > 0;
    public bool HasActiveRules => Rules.Any(r => r.Rule.IsActive);

    public bool KeepInTray { get => App.Settings.KeepInTray; set { App.Settings.KeepInTray = value; App.Settings.Save(); OnPropertyChanged(); } }
    public bool Notify { get => App.Settings.Notify; set { App.Settings.Notify = value; App.Settings.Save(); OnPropertyChanged(); } }
    public bool AutostartSupported => DesktopIntegration.AutostartSupported;

    public bool StartWithSession
    {
        get => DesktopIntegration.StartsWithSession;
        set
        {
            try { DesktopIntegration.StartsWithSession = value; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = Dialogs.ErrorAsync(ex.Message); }
            OnPropertyChanged();
        }
    }
    public bool IsPaused { get => _paused; set { if (SetProperty(ref _paused, value)) UpdateStatus(); } }

    public void OnActivated() => RefreshPresets();

    private void RefreshPresets()
    {
        var names = new List<string> { "" };
        names.AddRange(new PresetStore(AppServices.PresetsPath).Presets.Select(p => p.Name));
        PresetNames = names;
    }

    private void Save()
    {
        App.Settings.WatchRules = Rules.Select(r => r.Rule).ToList();
        App.Settings.Save();
        Apply();
        OnPropertyChanged(nameof(HasRules));
    }

    /// <summary>Vuelve a crear los vigilantes (conservando lo que estaba esperando a terminar de llegar).</summary>
    private void Apply()
    {
        var trackers = _watched.ToDictionary(w => w.Rule.Id, w => w.Tracker);
        foreach (var w in _watched) w.Watcher.Dispose();
        _watched.Clear();
        foreach (var rule in Rules.Select(r => r.Rule).Where(r => r.Enabled && r.HasAction && Directory.Exists(r.Folder)))
        {
            try
            {
                var tracker = trackers.GetValueOrDefault(rule.Id) ?? new ArrivalTracker();
                var watcher = new FileSystemWatcher(rule.Folder)
                {
                    IncludeSubdirectories = rule.IncludeSubfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                void OnPath(string path) { if (rule.Accepts(path)) tracker.Touch(path, DateTime.Now); }
                watcher.Created += (_, e) => OnPath(e.FullPath);
                watcher.Changed += (_, e) => OnPath(e.FullPath);
                watcher.Renamed += (_, e) => OnPath(e.FullPath);
                watcher.EnableRaisingEvents = true;
                _watched.Add(new Watched { Rule = rule, Watcher = watcher, Tracker = tracker });
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        }
        if (Rules.Any(r => r.Rule.IsActive)) _timer.Start(); else _timer.Stop();
        _ticks = 0;
        UpdateStatus();
    }

    private void Tick()
    {
        if (++_ticks % 15 == 0 && Rules.Any(r => r.Rule.Enabled && r.Rule.HasAction && Directory.Exists(r.Folder) && _watched.All(w => w.Rule.Id != r.Rule.Id))) { Apply(); return; }
        if (IsPaused || IsBusy) return;
        var now = DateTime.Now;
        if (_ticks % 150 == 1 && Rules.Select(r => r.Rule).FirstOrDefault(r => WatchCleanup.IsDue(r, now)) is { } due) { _ = CheckCleanupAsync(due, false); return; }
        foreach (var w in _watched)
        {
            var ready = w.Tracker.TakeReady(now, TimeSpan.FromSeconds(Math.Max(2, w.Rule.DelaySeconds)), Probe, IsLocked);
            if (ready.Count > 0) { _ = ProcessAsync(w.Rule, ready, w.Tracker); return; }
        }
        UpdateStatus();
    }

    private async Task ProcessAsync(WatchRule rule, List<string> files, ArrivalTracker? tracker)
    {
        IsBusy = true;
        UpdateStatus();
        try
        {
            foreach (var f in files) tracker?.Suppress(f, DateTime.Now.AddMinutes(2));
            var preset = rule.RenamePreset.Length == 0 ? null : new PresetStore(AppServices.PresetsPath).Find(rule.RenamePreset) is { } p ? PresetStore.Clone(p.Rules) : null;
            var outcome = await WatchScan.ProcessAsync(rule, files, preset, Antivirus, tracker);
            foreach (var o in outcome.Outputs) tracker?.Suppress(o, DateTime.Now.AddMinutes(2));
            foreach (var r in outcome.Results) AppServices.Record(r);
            foreach (var e in outcome.Log) Log.Insert(0, new LogEntry(e.Time, e.Rule, (e.File.Length > 0 ? e.File + ": " : "") + e.Result, e.IsError));
            if (outcome.Detected > 0 && App.Settings.Notify && Dialogs.Owner is { IsVisible: false })
                DesktopIntegration.Notify("GestionCarp", L.F("av_notify_detected", outcome.Detected));
            if (outcome.Processed > 0 && App.Settings.Notify && Dialogs.Owner is { IsVisible: false })
                DesktopIntegration.Notify("GestionCarp", L.F("watch_notify", outcome.Processed, rule.Name));
            while (Log.Count > 500) Log.RemoveAt(Log.Count - 1);
        }
        finally { IsBusy = false; UpdateStatus(); }
    }

    private async Task CheckCleanupAsync(WatchRule rule, bool manual)
    {
        IsBusy = true;
        try
        {
            var stale = await Task.Run(() => WatchCleanup.FindStale(rule, DateTime.Now));
            string text;
            if (stale.Count == 0) text = L.F("watch_clean_none", rule.CleanupDays);
            else if (rule.CleanupToRecycleBin)
            {
                var removed = TrashService.Send(stale.Select(s => s.Path).ToList());
                text = L.F("watch_clean_recycled", removed.Count, SizeFormatter.Format(stale.Where(s => removed.Contains(s.Path)).Sum(s => s.Size)));
            }
            else text = L.F("watch_clean_found", stale.Count, SizeFormatter.Format(stale.Sum(s => s.Size)), rule.CleanupDays);
            rule.LastCleanup = DateTime.Now;
            App.Settings.Save();
            if (stale.Count > 0 || manual) Log.Insert(0, new LogEntry(DateTime.Now, rule.Name, "🧹 " + text, false));
        }
        finally { IsBusy = false; }
    }

    private static long? Probe(string path)
    {
        try { var i = new FileInfo(path); return i.Exists ? i.Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsLocked(string path)
    {
        try { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void UpdateStatus()
    {
        foreach (var r in Rules) r.IsWatching = _watched.Any(w => w.Rule.Id == r.Rule.Id);
        Summary = Rules.Count == 0 ? L.T("watch_status_none")
            : IsPaused ? L.T("watch_status_paused")
            : L.F("watch_status", _watched.Count) + (_watched.Sum(w => w.Tracker.PendingCount) is > 0 and var n ? L.F("watch_status_pending", n) : "") + (IsBusy ? L.T("watch_status_busy") : "");
    }

    public void OnLanguageChanged() { foreach (var r in Rules) r.Refresh(); UpdateStatus(); _ = RefreshAntivirusAsync(); }
}
