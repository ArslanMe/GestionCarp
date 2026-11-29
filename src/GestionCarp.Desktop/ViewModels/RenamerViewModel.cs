using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Input;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Rename.Rules;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>Un campo editable de una regla (texto, número, casilla o desplegable), creado a partir de sus propiedades.</summary>
public sealed class RuleField : ObservableObject
{
    private readonly RenameRule _rule;
    private readonly PropertyInfo _property;

    public RuleField(RenameRule rule, PropertyInfo property)
    {
        _rule = rule;
        _property = property;
        if (property.PropertyType.IsEnum)
            Options = Enum.GetValues(property.PropertyType).Cast<object>().Select(v => new Choice(v, EnumKey(v))).ToList();
        rule.PropertyChanged += (_, e) => { if (e.PropertyName == property.Name) { OnPropertyChanged(nameof(Text)); OnPropertyChanged(nameof(Flag)); OnPropertyChanged(nameof(Option)); } };
    }

    /// <summary>Texto de la etiqueta: «rp_» + nombre de la propiedad (si no hay traducción, el nombre tal cual).</summary>
    public string Label
    {
        get
        {
            string key = LabelPrefix + _property.Name;
            return L.Has(key) ? L.T(key) : _property.Name;
        }
    }

    private const string LabelPrefix = "rp_";
    public bool IsText => _property.PropertyType == typeof(string) || _property.PropertyType == typeof(int);
    public bool IsFlag => _property.PropertyType == typeof(bool);
    public bool IsOption => _property.PropertyType.IsEnum;
    public IReadOnlyList<Choice>? Options { get; }

    public string Text
    {
        get => Convert.ToString(_property.GetValue(_rule), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (_property.PropertyType == typeof(int)) { if (int.TryParse(value, out int n)) _property.SetValue(_rule, n); }
            else _property.SetValue(_rule, value ?? "");
        }
    }

    public bool Flag { get => _property.GetValue(_rule) is true; set => _property.SetValue(_rule, value); }

    public Choice? Option
    {
        get => Options?.FirstOrDefault(o => Equals(o.Value, _property.GetValue(_rule)));
        set { if (value is not null) _property.SetValue(_rule, value.Value); }
    }

    /// <summary>Claves de los textos de los desplegables (las mismas que la versión de Windows).</summary>
    private static string EnumKey(object value) => value switch
    {
        RuleScope.Name => "scope_name",
        RuleScope.Extension => "scope_ext",
        RuleScope.NameAndExtension => "scope_both",
        NumberPlacement.ReplaceName => "place_replace",
        NumberPlacement.Prefix => "place_prefix",
        NumberPlacement.Suffix => "place_suffix",
        InsertPosition.Start => "inspos_start",
        InsertPosition.End => "inspos_end",
        InsertPosition.AtIndex => "inspos_index",
        RemoveMode.FirstChars => "remmode_first",
        RemoveMode.LastChars => "remmode_last",
        RemoveMode.Range => "remmode_range",
        RemoveMode.BetweenDelimiters => "remmode_between",
        CaseMode.Title => "casemode_title",
        CaseMode.Sentence => "casemode_sentence",
        CaseMode.Lower => "casemode_lower",
        CaseMode.Upper => "casemode_upper",
        _ => value.ToString() ?? "",
    };
}

/// <summary>Una fila de la vista previa del renombrado.</summary>
public sealed record PreviewRowViewModel(RenamePreviewRow Row)
{
    public string OriginalName => Row.OriginalName;
    public string NewName => Row.NewName;
    public string Folder => Path.GetDirectoryName(Row.SourcePath) ?? "";
    public string Message => Row.Message ?? "";
    public string StatusIcon => Row.Status switch
    {
        RenameStatus.Ready => "✔",
        RenameStatus.Warning => "⚠",
        RenameStatus.Error => "✖",
        RenameStatus.Skipped => "–",
        _ => "",
    };
    public bool IsError => Row.Status == RenameStatus.Error;
    public bool Changes => Row.IsMoving;
}

/// <summary>Pestaña «Renombrar»: lista de archivos, reglas en cadena, vista previa en vivo, renombrar y deshacer.</summary>
public sealed class RenamerViewModel : ObservableObject
{
    private static readonly string PresetsPath = Path.Combine(DesktopSettings.Folder, "presets.json");
    private static readonly string HistoryPath = Path.Combine(DesktopSettings.Folder, "historial.json");

    private readonly PresetStore _presets = new(PresetsPath);
    private readonly List<RenameItem> _items = new();
    private RenameRule? _selectedRule;
    private List<RenamePreviewRow> _plan = new();
    private IReadOnlyList<PreviewRowViewModel> _rows = Array.Empty<PreviewRowViewModel>();
    private IReadOnlyList<RuleField> _fields = Array.Empty<RuleField>();
    private string _summary = "";
    private RulePreset? _selectedPreset;
    private bool _renameSubtitles = true;

    public RenamerViewModel()
    {
        History = new UndoHistory(HistoryPath);
        RuleKinds = new[]
        {
            new Choice("num", "rule_num"), new Choice("replace", "rule_replace"), new Choice("insert", "rule_insert"),
            new Choice("remove", "rule_remove"), new Choice("case", "rule_case"), new Choice("clean", "rule_clean"),
            new Choice("series", "rule_series"), new Choice("meta", "rule_meta"),
        };
        Rules.CollectionChanged += (_, _) => Replan();
        AddFilesCommand = new RelayCommand(async () => AddPaths(await Dialogs.PickFilesAsync(L.T("ren_pick_files"))));
        AddFolderCommand = new RelayCommand(async () =>
        {
            var folder = await Dialogs.PickFolderAsync(L.T("ren_pick_folder"));
            if (folder is null) return;
            try { AddPaths(Directory.GetFiles(folder)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Dialogs.ErrorAsync(ex.Message); }
        });
        ClearCommand = new RelayCommand(() => { _items.Clear(); Replan(); }, () => _items.Count > 0);
        AddRuleCommand = new RelayCommand(p => AddRule(p as string ?? (p as Choice)?.Value as string ?? "num"));
        RemoveRuleCommand = new RelayCommand(() => { if (SelectedRule is { } r) Rules.Remove(r); }, () => SelectedRule is not null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => SelectedRule is not null && Rules.IndexOf(SelectedRule) > 0);
        MoveDownCommand = new RelayCommand(() => Move(1), () => SelectedRule is not null && Rules.IndexOf(SelectedRule) < Rules.Count - 1);
        RenameCommand = new RelayCommand(() => _ = RenameAsync(), () => _plan.Any(r => r.IsMoving));
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => History.CanUndo);
        SavePresetCommand = new RelayCommand(async () =>
        {
            var name = await Dialogs.PromptAsync(L.T("preset_save_title"), L.T("preset_save_prompt"), SelectedPreset?.Name ?? "");
            if (string.IsNullOrWhiteSpace(name)) return;
            _presets.Save(name, Rules);
            OnPropertyChanged(nameof(Presets));
        }, () => Rules.Count > 0);
    }

    public UndoHistory History { get; }
    public ObservableCollection<RenameRule> Rules { get; } = new();
    public IReadOnlyList<Choice> RuleKinds { get; }
    public IReadOnlyList<RulePreset> Presets => _presets.Presets;

    public ICommand AddFilesCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand AddRuleCommand { get; }
    public ICommand RemoveRuleCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand SavePresetCommand { get; }

    public IReadOnlyList<PreviewRowViewModel> Rows { get => _rows; private set => SetProperty(ref _rows, value); }
    public IReadOnlyList<RuleField> Fields { get => _fields; private set => SetProperty(ref _fields, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool HasItems => _items.Count > 0;

    public bool RenameSubtitles { get => _renameSubtitles; set { if (SetProperty(ref _renameSubtitles, value)) Replan(); } }

    public RenameRule? SelectedRule
    {
        get => _selectedRule;
        set
        {
            if (!SetProperty(ref _selectedRule, value)) return;
            Fields = value is null ? Array.Empty<RuleField>() : value.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.CanRead && p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null
                            && p.Name != nameof(RenameRule.IsEnabled)
                            && (p.PropertyType == typeof(string) || p.PropertyType == typeof(int) || p.PropertyType == typeof(bool) || p.PropertyType.IsEnum))
                .OrderBy(p => p.Name == nameof(RenameRule.Scope) ? 1 : 0)
                .Select(p => new RuleField(value, p))
                .ToList();
            RelayCommand.RefreshAll();
        }
    }

    /// <summary>Cargar un preset sustituye las reglas por una copia de las suyas.</summary>
    public RulePreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (!SetProperty(ref _selectedPreset, value) || value is null) return;
            Rules.Clear();
            foreach (var rule in PresetStore.Clone(value.Rules)) AddRuleInstance(rule);
            SelectedRule = Rules.FirstOrDefault();
        }
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        var known = new HashSet<string>(_items.Select(i => i.FullPath));
        foreach (var path in paths.Where(p => File.Exists(p) || Directory.Exists(p)))
            if (known.Add(Path.TrimEndingDirectorySeparator(path))) _items.Add(RenameItem.FromPath(path));
        _items.Sort((a, b) => NaturalStringComparer.Instance.Compare(a.FullPath, b.FullPath));
        OnPropertyChanged(nameof(HasItems));
        Replan();
    }

    private void AddRule(string kind)
    {
        RenameRule rule = kind switch
        {
            "replace" => new ReplaceRule(),
            "insert" => new InsertRule(),
            "remove" => new RemoveRule(),
            "case" => new CaseRule(),
            "clean" => new CleanupRule(),
            "series" => new SeriesTemplateRule(),
            "meta" => new MetadataRule(),
            _ => new NumberingRule { TextBefore = _items.Count > 0 ? Path.GetFileName(_items[0].Directory) + " - " : "" },
        };
        AddRuleInstance(rule);
        SelectedRule = rule;
    }

    private void AddRuleInstance(RenameRule rule)
    {
        rule.PropertyChanged += OnRuleChanged;
        Rules.Add(rule);
    }

    private void OnRuleChanged(object? sender, PropertyChangedEventArgs e) => Replan();

    private void Move(int delta)
    {
        if (SelectedRule is not { } rule) return;
        int index = Rules.IndexOf(rule);
        Rules.Move(index, index + delta);
        SelectedRule = rule;
    }

    private void Replan()
    {
        _plan = _items.Count == 0 ? new List<RenamePreviewRow>()
            : RenamePlanner.Plan(_items, Rules.ToList(), new RenamePlanOptions { RenameSubtitlesWithVideo = RenameSubtitles });
        Rows = _plan.Select(r => new PreviewRowViewModel(r)).ToList();
        int changes = _plan.Count(r => r.IsMoving), errors = _plan.Count(r => r.Status == RenameStatus.Error);
        Summary = _items.Count == 0 ? L.T("dren_empty") : L.F("dren_summary", _plan.Count, changes, errors);
        OnPropertyChanged(nameof(HasItems));
        RelayCommand.RefreshAll();
    }

    private async Task RenameAsync()
    {
        var operations = RenamePlanner.ToOperations(_plan);
        if (operations.Count == 0 || !await Dialogs.ConfirmAsync(L.F("dren_confirm", operations.Count))) return;
        var result = RenameExecutor.Execute(operations, L.F("dren_batch", operations.Count));
        if (!result.Success)
        {
            await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
            return;
        }
        History.Push(result.Batch!);
        Retarget(result.Executed);
    }

    private async Task UndoAsync()
    {
        if (History.Last is not { } last || !await Dialogs.ConfirmAsync(L.F("svc_undo", last.Description, last.Timestamp.ToString("g", Loc.Current.Culture)) + "?")) return;
        var result = History.UndoLast();
        if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
        else Retarget(result.Executed);
    }

    /// <summary>Tras renombrar o deshacer, la lista apunta a los nombres nuevos.</summary>
    private void Retarget(IReadOnlyList<RenameOperation> operations)
    {
        var map = operations.GroupBy(o => o.SourcePath).ToDictionary(g => g.Key, g => g.Last().TargetPath);
        for (int i = 0; i < _items.Count; i++)
            if (map.TryGetValue(_items[i].FullPath, out var target)) _items[i] = new RenameItem(target, _items[i].IsDirectory);
        Replan();
    }

    public void OnLanguageChanged()
    {
        var rule = SelectedRule;
        SelectedRule = null;
        SelectedRule = rule;
        Replan();
    }
}
