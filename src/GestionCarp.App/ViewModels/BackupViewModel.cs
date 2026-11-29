using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using GestionCarp.App.Services;
using GestionCarp.Core.Backup;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;

namespace GestionCarp.App.ViewModels;

/// <summary>Una línea del registro de copias.</summary>
public sealed record BackupLogEntry(DateTime Time, string Job, string Text, bool IsError);

/// <summary>
/// Pestaña «Copias»: copias de seguridad de carpetas a discos externos. Se lanzan solas al conectar el disco
/// (se reconoce por su nombre y tamaño, sea cual sea la letra) y nunca se pierde nada: lo borrado y las
/// versiones anteriores se apartan en una carpeta del propio disco.
/// </summary>
public sealed class BackupViewModel : ObservableObject
{
    private readonly DispatcherTimer _drivePoll = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Queue<(BackupJob Job, bool Auto)> _queue = new();
    private HashSet<string> _knownDrives = new(StringComparer.OrdinalIgnoreCase);
    private BackupJobViewModel? _selected;
    private bool _isRunning;
    private double _progress;
    private string _progressText = "";
    private CancellationTokenSource? _cts;

    public BackupViewModel()
    {
        foreach (var job in App.Settings.BackupJobs) Jobs.Add(new BackupJobViewModel(job, Save));
        Selected = Jobs.FirstOrDefault();

        AddCommand = new RelayCommand(Add, () => !IsRunning);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null && !IsRunning);
        ChangeSourceCommand = new RelayCommand(ChangeSource, () => Selected is not null && !IsRunning);
        ChangeTargetCommand = new RelayCommand(ChangeTarget, () => Selected is not null && !IsRunning);
        RunCommand = new RelayCommand(() => { if (Selected is { } s) Enqueue(s.Job, auto: false); },
            () => Selected is { IsConnected: true } s && Directory.Exists(s.Source) && !IsRunning);
        PreviewCommand = new RelayCommand(() => _ = PreviewAsync(), () => Selected is { IsConnected: true } s && Directory.Exists(s.Source) && !IsRunning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
        OpenTargetCommand = new RelayCommand(OpenTarget, () => Selected is { IsConnected: true });

        _drivePoll.Tick += (_, _) => PollDrives();
        _knownDrives = Drives().Select(d => d.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RefreshConnections();
        _drivePoll.Start();

        // Al arrancar: si el disco ya estaba conectado y hace rato que no se copia, se copia (sin molestar al abrir).
        var startup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        startup.Tick += (_, _) =>
        {
            startup.Stop();
            foreach (var job in Jobs.Where(j => j.Job.Enabled && j.Job.RunOnConnect && j.IsConnected
                                                && (j.Job.LastRun is not { } last || DateTime.Now - last > TimeSpan.FromHours(12))))
                Enqueue(job.Job, auto: true);
        };
        startup.Start();
    }

    public ObservableCollection<BackupJobViewModel> Jobs { get; } = new();
    public ObservableCollection<BackupLogEntry> Log { get; } = new();

    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ChangeSourceCommand { get; }
    public ICommand ChangeTargetCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand PreviewCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenTargetCommand { get; }

    public BackupJobViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(HasSelection)); }
    }

    public bool HasSelection => Selected is not null;
    public bool HasJobs => Jobs.Count > 0;
    public bool IsRunning { get => _isRunning; private set { if (SetProperty(ref _isRunning, value)) CommandManager.InvalidateRequerySuggested(); } }
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }

    /// <summary>Hay copias automáticas (para seguir en la bandeja al cerrar la ventana).</summary>
    public bool HasAutomaticJobs => Jobs.Any(j => j.Job.Enabled && j.Job.RunOnConnect);

    private void Save()
    {
        App.Settings.BackupJobs = Jobs.Select(j => j.Job).ToList();
        App.Settings.Save();
        RefreshConnections();
        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(HasAutomaticJobs));
    }

    // ---------- Discos ----------

    /// <summary>Unidades listas: (raíz, etiqueta, tamaño).</summary>
    private static List<(string Root, string Label, long Size)> Drives()
    {
        var list = new List<(string, string, long)>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.IsReady && drive.DriveType is DriveType.Removable or DriveType.Fixed or DriveType.Network)
                        list.Add((drive.RootDirectory.FullName, drive.VolumeLabel, drive.TotalSize));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    private void RefreshConnections()
    {
        var drives = Drives();
        foreach (var job in Jobs) job.SetTarget(BackupEngine.ResolveTarget(job.Job, drives));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Cada pocos segundos: si aparece un disco de alguna copia automática, se copia.</summary>
    private void PollDrives()
    {
        var drives = Drives();
        var now = drives.Select(d => d.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = drives.Where(d => !_knownDrives.Contains(d.Root)).ToList();
        bool changed = added.Count > 0 || _knownDrives.Any(r => !now.Contains(r));
        _knownDrives = now;
        if (!changed) return;
        RefreshConnections();
        foreach (var job in Jobs.Where(j => j.Job.Enabled && j.Job.RunOnConnect))
            if (BackupEngine.ResolveTarget(job.Job, added) is not null)
            {
                AddLog(job.Name, L.F("bk_connected", job.TargetDisplay), false);
                Enqueue(job.Job, auto: true);
            }
    }

    // ---------- Copiar ----------

    private void Enqueue(BackupJob job, bool auto)
    {
        if (_queue.Any(q => q.Job.Id == job.Id)) return;
        _queue.Enqueue((job, auto));
        if (!IsRunning) _ = RunQueueAsync();
    }

    private async Task RunQueueAsync()
    {
        while (_queue.Count > 0)
        {
            var (job, auto) = _queue.Dequeue();
            await RunAsync(job, auto);
        }
    }

    private async Task RunAsync(BackupJob job, bool auto)
    {
        var vm = Jobs.FirstOrDefault(j => j.Job.Id == job.Id);
        string? target = BackupEngine.ResolveTarget(job, Drives());
        if (vm is null || target is null || !Directory.Exists(job.Source)) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsRunning = true;
        Progress = 0;
        ProgressText = L.F("bk_planning", job.Name);
        if (auto) NotifyIfHidden(L.F("bk_started", job.Name, vm.TargetDisplay));
        var watch = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<BackupProgress>(p =>
            {
                Progress = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.FilesTotal > 0 ? (double)p.FilesDone / p.FilesTotal : 1;
                ProgressText = L.F("bk_progress", job.Name, p.FilesDone, p.FilesTotal, SizeFormatter.Format(p.BytesDone), SizeFormatter.Format(p.BytesTotal), p.Current);
            });
            var result = await Task.Run(() =>
            {
                var plan = BackupEngine.Plan(job.Source, target, job.Excludes, job.MirrorDeletes, token);
                return (Plan: plan, Result: BackupEngine.Execute(plan, job.Source, target, DateTime.Now, progress, token));
            }, token);

            var r = result.Result;
            string text = result.Plan.IsEmpty
                ? L.F("bk_nothing", result.Plan.Unchanged)
                : L.F("bk_done", r.Copied, r.Updated, r.Archived, SizeFormatter.Format(r.Bytes), watch.Elapsed.TotalSeconds);
            if (r.Cancelled) text = L.T("bk_cancelled") + " · " + text;
            if (r.Failed.Count > 0) text += " · " + L.F("bk_failed", r.Failed.Count);
            job.LastRun = DateTime.Now;
            job.LastResult = text;
            AddLog(job.Name, text, r.Failed.Count > 0);
            foreach (var (path, error) in r.Failed.Take(20)) AddLog(job.Name, $"{path}: {error}", true);
            if (auto) NotifyIfHidden(job.Name + ": " + text);
        }
        catch (OperationCanceledException)
        {
            AddLog(job.Name, L.T("bk_cancelled"), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            job.LastResult = ex.Message;
            AddLog(job.Name, L.F("exp_error", ex.Message), true);
        }
        finally
        {
            IsRunning = false;
            Progress = 0;
            ProgressText = "";
            _cts.Dispose();
            _cts = null;
            App.Settings.Save();
            vm.Refresh();
        }
    }

    private async Task PreviewAsync()
    {
        if (Selected is not { } vm || vm.TargetPath is not { } target) return;
        var job = vm.Job;
        IsRunning = true;
        ProgressText = L.F("bk_planning", job.Name);
        try
        {
            var plan = await Task.Run(() => BackupEngine.Plan(job.Source, target, job.Excludes, job.MirrorDeletes));
            string message = plan.IsEmpty
                ? L.F("bk_nothing", plan.Unchanged)
                : L.F("bk_preview", plan.Count(BackupActionKind.Copy), plan.Count(BackupActionKind.Update), plan.Count(BackupActionKind.Archive),
                      SizeFormatter.Format(plan.BytesToCopy), plan.Unchanged);
            IsRunning = false;
            ProgressText = "";
            if (!plan.IsEmpty && Dialogs.Confirm(message + "\n\n" + L.T("bk_preview_run"))) Enqueue(job, auto: false);
            else if (plan.IsEmpty) Dialogs.Info(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message);
        }
        finally
        {
            IsRunning = false;
            ProgressText = "";
        }
    }

    private void AddLog(string job, string text, bool error)
    {
        Log.Insert(0, new BackupLogEntry(DateTime.Now, job, text, error));
        while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
    }

    private static void NotifyIfHidden(string text)
    {
        if (System.Windows.Application.Current.MainWindow is { IsVisible: false }) TrayService.Notify("GestionCarp", text);
    }

    // ---------- Editar ----------

    private void Add()
    {
        var source = Dialogs.PickFolder(L.T("bk_pick_source"));
        if (source is null) return;
        var job = new BackupJob { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) is { Length: > 0 } n ? n : source, Source = source };
        if (!PickTarget(job)) return;
        var vm = new BackupJobViewModel(job, Save);
        Jobs.Add(vm);
        Selected = vm;
        Save();
    }

    /// <summary>Elige la carpeta de destino y recuerda su disco (etiqueta y tamaño) para reconocerlo después.</summary>
    private static bool PickTarget(BackupJob job)
    {
        var folder = Dialogs.PickFolder(L.T("bk_pick_target"));
        if (folder is null) return false;
        string root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? "";
        try
        {
            var drive = new DriveInfo(root);
            if (string.Equals(Path.GetPathRoot(job.Source), root, StringComparison.OrdinalIgnoreCase) && drive.DriveType == DriveType.Fixed
                && !Dialogs.Confirm(L.T("bk_same_disk")))
                return false;
            if (folder.StartsWith(Path.TrimEndingDirectorySeparator(job.Source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(job.Source), StringComparison.OrdinalIgnoreCase))
            {
                Dialogs.Error(L.T("bk_inside_source"));
                return false;
            }
            job.TargetLabel = drive.VolumeLabel;
            job.TargetDiskSize = drive.TotalSize;
            job.TargetFolder = Path.GetRelativePath(root, folder) is "." ? "" : Path.GetRelativePath(root, folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialogs.Error(ex.Message);
            return false;
        }
    }

    private void Remove()
    {
        if (Selected is not { } job || !Dialogs.Confirm(L.F("bk_remove_confirm", job.Name))) return;
        int index = Jobs.IndexOf(job);
        Jobs.Remove(job);
        Selected = Jobs.Count == 0 ? null : Jobs[Math.Min(index, Jobs.Count - 1)];
        Save();
    }

    private void ChangeSource()
    {
        if (Selected is not { } job) return;
        var folder = Dialogs.PickFolder(L.T("bk_pick_source"), job.Source);
        if (folder is not null) job.Source = folder;
    }

    private void ChangeTarget()
    {
        if (Selected is not { } job || !PickTarget(job.Job)) return;
        job.Refresh();
        Save();
    }

    private void OpenTarget()
    {
        if (Selected?.TargetPath is not { } target) return;
        try
        {
            Directory.CreateDirectory(target);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    public void OnLanguageChanged()
    {
        foreach (var job in Jobs) job.Refresh();
    }
}

/// <summary>Una copia de seguridad en la lista (guarda los cambios al momento).</summary>
public sealed class BackupJobViewModel : ObservableObject
{
    private readonly Action _save;
    private string? _targetPath;

    public BackupJobViewModel(BackupJob job, Action save)
    {
        Job = job;
        _save = save;
    }

    public BackupJob Job { get; }

    private void Change(Action apply, string name)
    {
        apply();
        OnPropertyChanged(name);
        Refresh();
        _save();
    }

    public string Name { get => Job.Name; set => Change(() => Job.Name = value ?? "", nameof(Name)); }
    public bool Enabled { get => Job.Enabled; set => Change(() => Job.Enabled = value, nameof(Enabled)); }
    public string Source { get => Job.Source; set => Change(() => Job.Source = (value ?? "").Trim().Trim('"'), nameof(Source)); }
    public bool RunOnConnect { get => Job.RunOnConnect; set => Change(() => Job.RunOnConnect = value, nameof(RunOnConnect)); }
    public bool MirrorDeletes { get => Job.MirrorDeletes; set => Change(() => Job.MirrorDeletes = value, nameof(MirrorDeletes)); }
    public string Excludes { get => Job.Excludes; set => Change(() => Job.Excludes = value ?? "", nameof(Excludes)); }

    /// <summary>Carpeta de destino si el disco está conectado ahora mismo.</summary>
    public string? TargetPath => _targetPath;
    public bool IsConnected => _targetPath is not null;

    public string TargetDisplay
    {
        get
        {
            string label = Job.TargetLabel.Length > 0 ? Job.TargetLabel : L.T("bk_no_label");
            string where = $"«{label}» ({SizeFormatter.Format(Job.TargetDiskSize)}) \\{Job.TargetFolder}";
            return _targetPath is null ? where : where + " → " + _targetPath;
        }
    }

    public string StateIcon => !Enabled ? "⏸" : IsConnected ? "🟢" : "⚪";
    public string StateText => IsConnected ? L.T("bk_disk_connected") : L.T("bk_disk_missing");

    public string LastText => Job.LastRun is { } last
        ? L.F("bk_last", last.ToString("g", Loc.Current.Culture), Job.LastResult ?? "")
        : L.T("bk_never");

    public void SetTarget(string? path)
    {
        if (_targetPath == path) return;
        _targetPath = path;
        Refresh();
    }

    public void Refresh()
    {
        foreach (var name in new[] { nameof(TargetPath), nameof(IsConnected), nameof(TargetDisplay), nameof(StateIcon), nameof(StateText), nameof(LastText) })
            OnPropertyChanged(name);
    }
}
