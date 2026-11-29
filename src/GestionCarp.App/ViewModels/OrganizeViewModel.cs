using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using GestionCarp.App.Services;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Organize;

namespace GestionCarp.App.ViewModels;

/// <summary>Pestaña «Organizar»: mueve o copia archivos a carpetas por fecha, tipo, extensión, cámara, artista…</summary>
public sealed class OrganizeViewModel : ObservableObject
{
    private readonly RenameService _service;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private List<string> _files = new();
    private List<OrganizeItem> _plan = new();
    private CancellationTokenSource? _cts;

    private string _source = "";
    private bool _includeSubfolders = true;
    private string _filter = "";
    private bool _sameDestination = true;
    private string _destination = "";
    private Choice? _preset;
    private string _template = "";
    private OrganizeAction _action = OrganizeAction.Move;
    private bool _numberConflicts = true;
    private bool _useMediaDate = true;
    private bool _removeEmpty = true;
    private bool _isBusy;
    private string _summary = L.T("org_initial");

    public OrganizeViewModel(RenameService service)
    {
        _service = service;
        _service.HistoryChanged += (_, _) => OnPropertyChanged(nameof(UndoDescription));
        _service.FilesChanged += (_, _) => { if (_files.Count > 0 && !IsBusy) _ = AnalyzeAsync(); };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = PlanAsync(); };

        Presets = Organizer.Presets.Select(p => new Choice(Organizer.PresetTemplate(p), p.Key)).ToList();
        _preset = Presets[0];
        _template = (string)_preset.Value;

        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(L.T("org_pick"), Source) is { } f) { Source = f; _ = AnalyzeAsync(); } }, () => !IsBusy);
        BrowseDestinationCommand = new RelayCommand(() => { if (Dialogs.PickFolder(L.T("org_pick_dest"), CleanDestination) is { } f) { SameDestination = false; Destination = f; } }, () => !IsBusy);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => !IsBusy && CleanSource.Length > 0);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        RunCommand = new RelayCommand(() => _ = RunAsync(), () => !IsBusy && _plan.Any(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed));
        UndoCommand = new RelayCommand(() => _service.UndoWithConfirmation(), () => !IsBusy && _service.CanUndo);
    }

    public ObservableCollection<OrganizeRowViewModel> Rows { get; } = new();
    public IReadOnlyList<Choice> Presets { get; private set; }

    public ICommand BrowseCommand { get; }
    public ICommand BrowseDestinationCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand UndoCommand { get; }

    public string Source { get => _source; set => SetProperty(ref _source, value ?? ""); }
    public bool IncludeSubfolders { get => _includeSubfolders; set { if (SetProperty(ref _includeSubfolders, value) && _files.Count > 0) _ = AnalyzeAsync(); } }
    public string Filter { get => _filter; set => SetProperty(ref _filter, value ?? ""); }

    public bool SameDestination
    {
        get => _sameDestination;
        set { if (SetProperty(ref _sameDestination, value)) { OnPropertyChanged(nameof(CleanDestination)); Replan(); } }
    }

    public string Destination { get => _destination; set { if (SetProperty(ref _destination, value ?? "")) Replan(); } }

    /// <summary>Al elegir un ejemplo se rellena la plantilla (que se puede retocar a mano).</summary>
    public Choice? Preset
    {
        get => _preset;
        set
        {
            if (!SetProperty(ref _preset, value) || value is null) return;
            _template = (string)value.Value;
            OnPropertyChanged(nameof(Template));
            Replan();
        }
    }

    public string Template { get => _template; set { if (SetProperty(ref _template, value ?? "")) Replan(); } }

    public bool IsCopy
    {
        get => _action == OrganizeAction.Copy;
        set { _action = value ? OrganizeAction.Copy : OrganizeAction.Move; OnPropertyChanged(); OnPropertyChanged(nameof(IsMove)); UpdateSummary(); }
    }

    public bool IsMove { get => !IsCopy; set => IsCopy = !value; }
    public bool NumberConflicts { get => _numberConflicts; set { if (SetProperty(ref _numberConflicts, value)) Replan(); } }
    public bool UseMediaDate { get => _useMediaDate; set { if (SetProperty(ref _useMediaDate, value)) Replan(); } }
    public bool RemoveEmpty { get => _removeEmpty; set => SetProperty(ref _removeEmpty, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string UndoDescription => _service.UndoDescription;
    public bool HasRows => Rows.Count > 0;

    private string CleanSource => Source.Trim().Trim('"');
    public string CleanDestination => SameDestination || Destination.Trim().Length == 0 ? CleanSource : Destination.Trim().Trim('"');

    private void Replan()
    {
        if (_files.Count == 0) return;
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Busca los archivos de la carpeta y calcula adónde irá cada uno.</summary>
    public async Task AnalyzeAsync()
    {
        string source = CleanSource;
        if (!Directory.Exists(source))
        {
            Summary = L.F("folder_not_exists", source);
            return;
        }
        var patterns = WildcardPattern.ParseList(Filter);
        bool recursive = IncludeSubfolders;
        IsBusy = true;
        Summary = L.T("exp_scanning");
        try
        {
            _files = await Task.Run(() => Directory.EnumerateFiles(source, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                })
                .Where(f => patterns.Count == 0 || patterns.Any(p => p.IsMatch(Path.GetFileName(f))))
                .ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Summary = L.F("exp_error", ex.Message);
            IsBusy = false;
            return;
        }
        IsBusy = false;
        await PlanAsync();
    }

    private async Task PlanAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var options = new OrganizeOptions
        {
            Destination = CleanDestination,
            Template = Template.Trim().Length == 0 ? "." : Template,
            Action = _action,
            NumberConflicts = NumberConflicts,
            UseMediaDate = UseMediaDate,
        };
        var files = _files;
        IsBusy = true;
        Summary = L.F("org_working", files.Count);
        try
        {
            _plan = await Task.Run(() => Organizer.Plan(files, options, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            Rows.Clear();
            foreach (var item in _plan) Rows.Add(new OrganizeRowViewModel(item, CleanSource, options.Destination));
            OnPropertyChanged(nameof(HasRows));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) IsBusy = false;
        }
        UpdateSummary();
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateSummary()
    {
        if (_files.Count == 0)
        {
            Summary = L.T(CleanSource.Length == 0 ? "org_initial" : "org_nothing");
            return;
        }
        var todo = _plan.Where(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed).ToList();
        int folders = todo.Select(p => Path.GetDirectoryName(p.Target)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var parts = new List<string> { L.F(IsCopy ? "org_sum_copy" : "org_sum_move", todo.Count, folders) };
        int inPlace = _plan.Count(p => p.Status == OrganizeStatus.InPlace);
        int renamed = _plan.Count(p => p.Status == OrganizeStatus.Renamed);
        int skipped = _plan.Count(p => p.Status is OrganizeStatus.Skipped or OrganizeStatus.Error);
        if (inPlace > 0) parts.Add(L.F("org_sum_inplace", inPlace));
        if (renamed > 0) parts.Add(L.F("org_sum_renamed", renamed));
        if (skipped > 0) parts.Add(L.F("org_sum_skipped", skipped));
        Summary = string.Join(" · ", parts);
    }

    private async Task RunAsync()
    {
        var todo = _plan.Where(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed).ToList();
        if (todo.Count == 0)
        {
            Dialogs.Info(L.T("org_nothing"));
            return;
        }
        int folders = todo.Select(p => Path.GetDirectoryName(p.Target)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string key = IsCopy ? "org_confirm_copy" : "org_confirm_move";
        if (!Dialogs.Confirm(L.F(key, todo.Count, folders, CleanDestination) + "\n\n" + L.T("confirm_undo_hint"))) return;

        IsBusy = true;
        Summary = L.F("org_working", todo.Count);
        var plan = _plan;
        var action = _action;
        string source = CleanSource;
        bool removeEmpty = RemoveEmpty && !IsCopy;
        string description = L.F(IsCopy ? "org_batch_copy" : "org_batch_move", todo.Count);
        try
        {
            var result = await Task.Run(() => Organizer.Execute(plan, action, source, removeEmpty, description));
            if (!result.Success) Dialogs.Error(result.Error ?? L.T("err_unknown"));
            else _service.Record(result);
        }
        finally
        {
            IsBusy = false;
        }
        await AnalyzeAsync();
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(UndoDescription));
        int index = _preset is null ? 0 : Presets.ToList().IndexOf(_preset);
        Presets = Organizer.Presets.Select(p => new Choice(Organizer.PresetTemplate(p), p.Key)).ToList();
        OnPropertyChanged(nameof(Presets));
        _preset = Presets[Math.Max(0, index)];
        OnPropertyChanged(nameof(Preset));
        if (_files.Count > 0) Replan(); else UpdateSummary();
    }
}

public sealed class OrganizeRowViewModel
{
    public OrganizeRowViewModel(OrganizeItem item, string source, string destination)
    {
        Item = item;
        File = Relative(source, item.Source);
        Target = Relative(destination, item.Target);
        Icon = MediaFiles.Categorize(item.Source) switch
        {
            FileCategory.Video => "🎬",
            FileCategory.Audio => "🎵",
            FileCategory.Image => "🖼",
            FileCategory.Subtitle => "💬",
            FileCategory.Archive => "📦",
            _ => "📄",
        };
    }

    public OrganizeItem Item { get; }
    public string File { get; }
    public string Target { get; }
    public string Icon { get; }
    public OrganizeStatus Status => Item.Status;
    public string? Message => Item.Message;

    public string StatusIcon => Item.Status switch
    {
        OrganizeStatus.Ready => "→",
        OrganizeStatus.Renamed => "⚠",
        OrganizeStatus.InPlace => "=",
        OrganizeStatus.Error => "✖",
        _ => "–",
    };

    private static string Relative(string root, string path)
    {
        try { return Path.GetRelativePath(root, path); }
        catch (ArgumentException) { return path; }
    }
}
