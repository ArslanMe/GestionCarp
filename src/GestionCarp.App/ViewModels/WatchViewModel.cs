using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Security;
using GestionCarp.Core.Watch;

namespace GestionCarp.App.ViewModels;

/// <summary>Pestaña «Vigilar»: carpetas que se organizan o renombran solas cuando llega algo nuevo.</summary>
public sealed class WatchViewModel : ObservableObject
{
    private static readonly string PresetsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "presets.json");

    private readonly FolderWatchService _watcher;
    private WatchRuleViewModel? _selected;
    private string _status = "";
    private IReadOnlyList<string> _presetNames = Array.Empty<string>();

    private readonly Action<string> _sendToCleanup;

    public WatchViewModel(RenameService service, Action<string> sendToCleanup)
    {
        _sendToCleanup = sendToCleanup;
        _watcher = new FolderWatchService(service, () => App.Settings.Save());
        _watcher.StateChanged += UpdateStatus;
        _watcher.Processed += OnProcessed;
        _watcher.CleanupChecked += OnCleanupChecked;
        _watcher.Paused = App.Settings.WatchPaused;
        TrayService.PauseToggled += () => IsPaused = !IsPaused;

        foreach (var rule in App.Settings.WatchRules) Rules.Add(new WatchRuleViewModel(rule, Save));
        Selected = Rules.FirstOrDefault();
        Templates = Organizer.Presets.Select(Organizer.PresetTemplate).ToList();
        RefreshPresets();

        AddCommand = new RelayCommand(Add);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null);
        BrowseCommand = new RelayCommand(() => Browse(destination: false), () => Selected is not null);
        BrowseDestinationCommand = new RelayCommand(() => Browse(destination: true), () => Selected is not null);
        ProcessNowCommand = new RelayCommand(ProcessNow, () => Selected is { Rule.HasAction: true } s && Directory.Exists(s.Folder) && !_watcher.IsBusy);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => Selected is not null && Directory.Exists(Selected.Folder));
        ClearLogCommand = new RelayCommand(() => Log.Clear(), () => Log.Count > 0);
        CheckCleanupCommand = new RelayCommand(() => { if (Selected is { } r) _ = _watcher.CheckCleanupAsync(r.Rule, manual: true); },
            () => Selected is { CleanupEnabled: true } s && Directory.Exists(s.Folder) && !_watcher.IsBusy);
        OpenCleanupCommand = new RelayCommand(() => { if (Selected is { } r) _sendToCleanup(r.Folder); },
            () => Selected is not null && Directory.Exists(Selected.Folder));
        ChooseAntivirusCommand = new RelayCommand(ChooseAntivirus);
        _watcher.Apply(App.Settings.WatchRules);
        _ = RefreshAntivirusAsync();
    }

    private string _antivirusStatus = "";
    private bool _antivirusAvailable;

    public ICommand ChooseAntivirusCommand { get; }

    /// <summary>mi-antivirus está instalado y responde (se muestran sus opciones en las reglas).</summary>
    public bool AntivirusAvailable { get => _antivirusAvailable; private set => SetProperty(ref _antivirusAvailable, value); }

    public string AntivirusStatus { get => _antivirusStatus; private set => SetProperty(ref _antivirusStatus, value); }

    /// <summary>Busca el antivirus y comprueba que responde («version --json»).</summary>
    private async Task RefreshAntivirusAsync()
    {
        AntivirusStatus = L.T("av_checking");
        var folder = AntivirusClient.Locate(App.Settings.AntivirusFolder);
        var client = folder is null ? null : new AntivirusClient(folder);
        var info = client is null ? null : await client.ProbeAsync();
        _watcher.Antivirus = info is null ? null : client;
        AntivirusAvailable = info is not null;
        AntivirusStatus = info is not null ? L.F("av_ready", info.Name, info.Version)
            : folder is null ? L.T("av_not_found") : L.T("av_not_responding");
    }

    private void ChooseAntivirus()
    {
        var folder = Dialogs.PickFolder(L.T("av_pick_folder"), App.Settings.AntivirusFolder is { Length: > 0 } f ? f : _watcher.Antivirus?.Folder);
        if (folder is null) return;
        if (!AntivirusClient.LooksInstalled(folder))
        {
            Dialogs.Error(L.T("av_bad_folder"));
            return;
        }
        App.Settings.AntivirusFolder = folder;
        App.Settings.Save();
        _ = RefreshAntivirusAsync();
    }

    public ObservableCollection<WatchRuleViewModel> Rules { get; } = new();

    /// <summary>Lo que ha hecho la vigilancia, lo más reciente arriba.</summary>
    public ObservableCollection<WatchLogEntry> Log { get; } = new();

    public IReadOnlyList<string> Templates { get; private set; }

    /// <summary>Presets del renombrador ("" = no renombrar).</summary>
    public IReadOnlyList<string> PresetNames { get => _presetNames; private set => SetProperty(ref _presetNames, value); }

    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand BrowseDestinationCommand { get; }
    public ICommand ProcessNowCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand CheckCleanupCommand { get; }
    public ICommand OpenCleanupCommand { get; }

    public WatchRuleViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(HasSelection)); }
    }

    public bool HasSelection => Selected is not null;
    public bool HasRules => Rules.Count > 0;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public bool IsPaused
    {
        get => _watcher.Paused;
        set
        {
            if (_watcher.Paused == value) return;
            _watcher.Paused = value;
            App.Settings.WatchPaused = value;
            App.Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool KeepInTray
    {
        get => App.Settings.WatchKeepInTray;
        set { App.Settings.WatchKeepInTray = value; App.Settings.Save(); OnPropertyChanged(); }
    }

    public bool Notify
    {
        get => App.Settings.WatchNotify;
        set { App.Settings.WatchNotify = value; App.Settings.Save(); OnPropertyChanged(); }
    }

    public bool StartWithWindows
    {
        get
        {
            try { return TrayService.StartsWithWindows; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
        set
        {
            try { TrayService.StartsWithWindows = value; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Dialogs.Error(ex.Message); }
            OnPropertyChanged();
        }
    }

    /// <summary>Hay alguna carpeta que vigilar (para decidir si la ventana se oculta en la bandeja al cerrar).</summary>
    public bool HasActiveRules => Rules.Any(r => r.Rule.IsActive);

    /// <summary>Al entrar en la pestaña: los presets pueden haber cambiado en el renombrador.</summary>
    public void OnActivated() => RefreshPresets();

    private void RefreshPresets()
    {
        var names = new List<string> { "" };
        names.AddRange(new PresetStore(PresetsPath).Presets.Select(p => p.Name));
        foreach (var rule in Rules.Where(r => r.RenamePreset.Length > 0 && !names.Contains(r.RenamePreset)))
            names.Add(rule.RenamePreset); // el preset ya no existe, pero se muestra (y se avisa al procesar)
        PresetNames = names;
    }

    private void Save()
    {
        App.Settings.WatchRules = Rules.Select(r => r.Rule).ToList();
        App.Settings.Save();
        _watcher.Apply(App.Settings.WatchRules);
        OnPropertyChanged(nameof(HasActiveRules));
        OnPropertyChanged(nameof(HasRules));
    }

    private void Add()
    {
        var folder = Dialogs.PickFolder(L.T("watch_pick_folder"), DefaultDownloads());
        if (folder is null) return;
        var rule = new WatchRule { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } n ? n : folder, Folder = folder };
        var vm = new WatchRuleViewModel(rule, Save);
        Rules.Add(vm);
        Selected = vm;
        Save();
    }

    private static string? DefaultDownloads()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(path) ? path : null;
    }

    private void Remove()
    {
        if (Selected is not { } rule) return;
        if (!Dialogs.Confirm(L.F("watch_remove_confirm", rule.Name))) return;
        int index = Rules.IndexOf(rule);
        Rules.Remove(rule);
        Selected = Rules.Count == 0 ? null : Rules[Math.Min(index, Rules.Count - 1)];
        Save();
    }

    private void Browse(bool destination)
    {
        if (Selected is not { } rule) return;
        var folder = Dialogs.PickFolder(L.T(destination ? "org_pick_dest" : "watch_pick_folder"), destination ? rule.Destination : rule.Folder);
        if (folder is null) return;
        if (destination) rule.Destination = folder; else rule.Folder = folder;
    }

    private void ProcessNow()
    {
        if (Selected is not { } rule) return;
        int count = WatchProcessor.ExistingFiles(rule.Rule).Count;
        if (count == 0)
        {
            Dialogs.Info(L.T("watch_nothing_now"));
            return;
        }
        if (!Dialogs.Confirm(L.F("watch_process_confirm", count, rule.Name))) return;
        _ = _watcher.ProcessExistingAsync(rule.Rule);
    }

    private void OpenFolder()
    {
        if (Selected is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Selected.Folder}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private void OnProcessed(WatchOutcome outcome, bool manual)
    {
        foreach (var entry in outcome.Log) Log.Insert(0, entry);
        while (Log.Count > 500) Log.RemoveAt(Log.Count - 1);
        CommandManager.InvalidateRequerySuggested();

        if (outcome.Detected > 0 && Notify && System.Windows.Application.Current.MainWindow is { IsVisible: false })
            TrayService.Notify("GestionCarp", L.F("av_notify_detected", outcome.Detected));
        if (outcome.Processed > 0 && !manual && Notify && System.Windows.Application.Current.MainWindow is { IsVisible: false })
        {
            var rule = outcome.Log.FirstOrDefault()?.Rule ?? "";
            TrayService.Notify("GestionCarp", L.F("watch_notify", outcome.Processed, rule));
        }
        if (manual && outcome.Processed == 0 && outcome.Log.Count == 0)
            Dialogs.Info(L.T("watch_nothing_done"));
    }

    /// <summary>Resultado de la limpieza programada: se apunta en la actividad y se avisa.</summary>
    private void OnCleanupChecked(WatchRule rule, List<StaleFile> stale, IReadOnlyCollection<string> recycled, bool manual)
    {
        var now = DateTime.Now;
        long bytes = stale.Sum(f => f.Size);
        string text;
        bool error = false;
        if (stale.Count == 0)
            text = L.F("watch_clean_none", rule.CleanupDays);
        else if (recycled.Count > 0)
        {
            long freed = stale.Where(f => recycled.Contains(f.Path)).Sum(f => f.Size);
            text = L.F("watch_clean_recycled", recycled.Count, GestionCarp.Core.Common.SizeFormatter.Format(freed));
            foreach (var file in stale.Where(f => recycled.Contains(f.Path)))
                Log.Insert(0, new WatchLogEntry(now, rule.Name, Path.GetFileName(file.Path), L.F("watch_clean_file", file.Days), false));
        }
        else
        {
            text = L.F("watch_clean_found", stale.Count, GestionCarp.Core.Common.SizeFormatter.Format(bytes), rule.CleanupDays);
            if (rule.CleanupToRecycleBin && !RecycleBin.HasRecycleBin(rule.Folder)) text += " " + L.T("watch_clean_no_bin");
            error = !manual;
        }
        Log.Insert(0, new WatchLogEntry(now, rule.Name, "🧹", text, error));
        while (Log.Count > 500) Log.RemoveAt(Log.Count - 1);
        if (stale.Count > 0 && Notify && System.Windows.Application.Current.MainWindow is { IsVisible: false })
            TrayService.Notify("GestionCarp", rule.Name + ": " + text);
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateStatus()
    {
        foreach (var rule in Rules) rule.IsWatching = _watcher.IsWatching(rule.Rule);
        if (Rules.Count == 0) Status = L.T("watch_status_none");
        else if (_watcher.Paused) Status = L.T("watch_status_paused");
        else
        {
            Status = L.F("watch_status", _watcher.ActiveCount);
            if (_watcher.PendingCount > 0) Status += L.F("watch_status_pending", _watcher.PendingCount);
            if (_watcher.IsBusy) Status += L.T("watch_status_busy");
        }
    }

    public void OnLanguageChanged()
    {
        Templates = Organizer.Presets.Select(Organizer.PresetTemplate).ToList();
        OnPropertyChanged(nameof(Templates));
        foreach (var rule in Rules) rule.RefreshTexts();
        UpdateStatus(); _ = RefreshAntivirusAsync();
    }
}

/// <summary>Una carpeta vigilada en la lista (guarda los cambios al momento).</summary>
public sealed class WatchRuleViewModel : ObservableObject
{
    private readonly Action _save;
    private bool _isWatching;

    public WatchRuleViewModel(WatchRule rule, Action save)
    {
        Rule = rule;
        _save = save;
    }

    public WatchRule Rule { get; }

    private void Change(Action apply, string name)
    {
        apply();
        OnPropertyChanged(name);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StateIcon));
        _save();
    }

    public string Name { get => Rule.Name; set => Change(() => Rule.Name = value ?? "", nameof(Name)); }
    public bool Enabled { get => Rule.Enabled; set => Change(() => Rule.Enabled = value, nameof(Enabled)); }
    public string Folder { get => Rule.Folder; set => Change(() => Rule.Folder = (value ?? "").Trim().Trim('"'), nameof(Folder)); }
    public bool IncludeSubfolders { get => Rule.IncludeSubfolders; set => Change(() => Rule.IncludeSubfolders = value, nameof(IncludeSubfolders)); }
    public string Patterns { get => Rule.Patterns; set => Change(() => Rule.Patterns = value ?? "", nameof(Patterns)); }
    public int DelaySeconds { get => Rule.DelaySeconds; set => Change(() => Rule.DelaySeconds = Math.Clamp(value, 2, 3600), nameof(DelaySeconds)); }
    public string RenamePreset { get => Rule.RenamePreset; set => Change(() => Rule.RenamePreset = value ?? "", nameof(RenamePreset)); }
    public bool Organize { get => Rule.Organize; set => Change(() => Rule.Organize = value, nameof(Organize)); }
    public string Template { get => Rule.Template; set => Change(() => Rule.Template = value ?? "", nameof(Template)); }
    public string Destination { get => Rule.Destination; set => Change(() => Rule.Destination = (value ?? "").Trim().Trim('"'), nameof(Destination)); }

    public bool IsCopy
    {
        get => Rule.OrganizeAction == OrganizeAction.Copy;
        set { Change(() => Rule.OrganizeAction = value ? OrganizeAction.Copy : OrganizeAction.Move, nameof(IsCopy)); OnPropertyChanged(nameof(IsMove)); }
    }

    public bool IsMove { get => !IsCopy; set => IsCopy = !value; }

    public bool ScanWithAntivirus { get => Rule.ScanWithAntivirus; set => Change(() => Rule.ScanWithAntivirus = value, nameof(ScanWithAntivirus)); }
    public bool AntivirusQuarantine { get => Rule.AntivirusQuarantine; set => Change(() => Rule.AntivirusQuarantine = value, nameof(AntivirusQuarantine)); }
    public bool CleanupEnabled { get => Rule.CleanupEnabled; set => Change(() => Rule.CleanupEnabled = value, nameof(CleanupEnabled)); }
    public int CleanupDays { get => Rule.CleanupDays; set => Change(() => Rule.CleanupDays = Math.Clamp(value, 1, 3650), nameof(CleanupDays)); }

    public bool CleanupToRecycleBin
    {
        get => Rule.CleanupToRecycleBin;
        set { Change(() => Rule.CleanupToRecycleBin = value, nameof(CleanupToRecycleBin)); OnPropertyChanged(nameof(CleanupNotifyOnly)); }
    }

    public bool CleanupNotifyOnly { get => !CleanupToRecycleBin; set => CleanupToRecycleBin = !value; }

    public string LastCleanupText => Rule.LastCleanup is { } d ? L.F("watch_clean_last", d.ToString("g", Loc.Current.Culture)) : "";

    /// <summary>Se está vigilando ahora (la carpeta existe y la regla está activa).</summary>
    public bool IsWatching
    {
        get => _isWatching;
        set { if (SetProperty(ref _isWatching, value)) OnPropertyChanged(nameof(StateIcon)); }
    }

    public string StateIcon => !Enabled ? "⏸" : IsWatching || (Rule.CleanupEnabled && !Rule.HasAction && Directory.Exists(Rule.Folder)) ? "🟢" : "⚠";

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (!Rule.HasAction && !Rule.CleanupEnabled) return L.T("watch_sum_nothing");
            if (Rule.CleanupEnabled) parts.Add(L.F(Rule.CleanupToRecycleBin ? "watch_sum_clean_bin" : "watch_sum_clean", Rule.CleanupDays));
            if (Rule.ScanWithAntivirus && Rule.HasAction) parts.Add(L.T("av_sum"));
            if (Rule.RenamePreset.Length > 0) parts.Add(L.F("watch_sum_rename", Rule.RenamePreset));
            if (Rule.Organize) parts.Add(L.F(IsCopy ? "watch_sum_copy" : "watch_sum_move", Rule.Template));
            if (Rule.Patterns.Trim().Length > 0) parts.Add(Rule.Patterns.Trim());
            if (!Directory.Exists(Rule.Folder)) parts.Add(L.T("watch_sum_missing"));
            return string.Join(" · ", parts);
        }
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StateIcon));
        OnPropertyChanged(nameof(LastCleanupText));
    }
}
