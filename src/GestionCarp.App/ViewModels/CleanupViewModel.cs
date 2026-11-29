using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.Core.Cleanup;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;

namespace GestionCarp.App.ViewModels;

/// <summary>Pestaña «Limpiar»: propone qué sobra en una carpeta y lo manda a la Papelera.</summary>
public sealed class CleanupViewModel : ObservableObject
{
    private string _folder = "";
    private bool _findDuplicates = true;
    private int _largeMinMb = 500;
    private int _oldMonths = 12;
    private bool _isBusy;
    private string _status = L.T("clean_status_initial");
    private CleanupGroupViewModel? _selectedGroup;
    private CleanupItemViewModel? _selectedItem;
    private CancellationTokenSource? _cts;
    private bool _analyzed;

    public CleanupViewModel()
    {
        BrowseCommand = new RelayCommand(Browse, () => !IsBusy);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => !IsBusy && Folder.Trim().Length > 0);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        DeleteCommand = new RelayCommand(Delete, () => !IsBusy && CheckedItems.Any());
        CheckGroupCommand = new RelayCommand(() => SetGroup(true), () => SelectedGroup is not null);
        UncheckGroupCommand = new RelayCommand(() => SetGroup(false), () => SelectedGroup is not null);
        OpenLocationCommand = new RelayCommand(OpenLocation, () => SelectedItem is not null);
    }

    public ICommand BrowseCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand CheckGroupCommand { get; }
    public ICommand UncheckGroupCommand { get; }
    public ICommand OpenLocationCommand { get; }

    public ObservableCollection<CleanupGroupViewModel> Groups { get; } = new();

    public string Folder { get => _folder; set => SetProperty(ref _folder, value ?? ""); }
    public bool FindDuplicates { get => _findDuplicates; set => SetProperty(ref _findDuplicates, value); }
    public int LargeMinMb { get => _largeMinMb; set => SetProperty(ref _largeMinMb, Math.Max(1, value)); }
    public int OldMonths { get => _oldMonths; set => SetProperty(ref _oldMonths, Math.Max(1, value)); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool HasGroups => Groups.Count > 0;

    /// <summary>Después de analizar sin encontrar nada.</summary>
    public bool IsClean => _analyzed && Groups.Count == 0 && !IsBusy;

    public CleanupGroupViewModel? SelectedGroup
    {
        get => _selectedGroup;
        set { if (SetProperty(ref _selectedGroup, value)) SelectedItem = value?.Items.FirstOrDefault(); }
    }

    public CleanupItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set { if (SetProperty(ref _selectedItem, value)) OnPropertyChanged(nameof(PreviewPath)); }
    }

    public string? PreviewPath => SelectedItem?.Item.Path;

    private IEnumerable<CleanupItemViewModel> CheckedItems => Groups.SelectMany(g => g.Items).Where(i => i.IsChecked);

    public string SelectionText
    {
        get
        {
            var marked = CheckedItems.ToList();
            return marked.Count == 0 ? L.T("clean_none_checked") : L.F("clean_checked", marked.Count, SizeFormatter.Format(marked.Sum(i => i.Item.Size)));
        }
    }

    /// <summary>Desde el Explorador u otra pestaña: analizar esta carpeta.</summary>
    public void Start(string folder)
    {
        Folder = folder;
        _ = AnalyzeAsync();
    }

    private void Browse()
    {
        var folder = Dialogs.PickFolder(L.T("clean_pick"), Folder);
        if (folder is null) return;
        Start(folder);
    }

    public async Task AnalyzeAsync()
    {
        string folder = Folder.Trim().Trim('"');
        if (!Directory.Exists(folder))
        {
            Status = L.F("folder_not_exists", folder);
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsBusy = true;
        _analyzed = false;
        Groups.Clear();
        SelectedGroup = null;
        RaiseTotals();
        var options = new CleanupOptions
        {
            FindDuplicates = FindDuplicates,
            LargeFileMin = LargeMinMb * 1024L * 1024,
            OldDays = OldMonths * 30,
        };
        var progress = new Progress<string>(text => { if (IsBusy) Status = text; });
        var scanProgress = new Progress<int>(n => { if (IsBusy) Status = L.F("exp_scanning_n", n); });
        var watch = Stopwatch.StartNew();

        try
        {
            var items = await Task.Run(() =>
            {
                var root = TreeScanner.Scan(folder, new TreeScanOptions
                {
                    IncludeFiles = true,
                    IncludeHidden = true, // si no, una carpeta con archivos ocultos parecería vacía
                    ExcludePatterns = new List<string> { "$RECYCLE.BIN", "System Volume Information" },
                }, scanProgress, token);
                return CleanupAdvisor.Analyze(root, options, DateTime.Now, progress, token);
            }, token);

            foreach (var group in items.GroupBy(i => i.Kind).OrderBy(g => g.Key))
                Groups.Add(new CleanupGroupViewModel(group.Key, group.Select(i => new CleanupItemViewModel(i, folder, RaiseTotals)), RaiseTotals));
            SelectedGroup = Groups.FirstOrDefault();
            long total = items.Sum(i => i.Size);
            Status = items.Count == 0
                ? L.F("clean_done_none", watch.Elapsed.TotalSeconds)
                : L.F("clean_done", items.Count, SizeFormatter.Format(total), watch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            Status = L.T("exp_cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = L.F("exp_error", ex.Message);
        }
        finally
        {
            IsBusy = false;
            _analyzed = true;
            _cts.Dispose();
            _cts = null;
            RaiseTotals();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(IsClean));
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetGroup(bool value)
    {
        if (SelectedGroup is null) return;
        foreach (var item in SelectedGroup.Items) item.SetChecked(value);
        SelectedGroup.Refresh();
        RaiseTotals();
    }

    private void Delete()
    {
        var marked = CheckedItems.ToList();
        if (marked.Count == 0) return;
        long bytes = marked.Sum(i => i.Item.Size);

        string message = L.F("clean_confirm", marked.Count, SizeFormatter.Format(bytes));
        var noBin = marked.Where(i => !RecycleBin.HasRecycleBin(i.Item.Path)).ToList();
        if (noBin.Count > 0) message += "\n\n" + L.F("clean_confirm_permanent", noBin.Count);
        if (!Dialogs.Confirm(message)) return;

        // Las carpetas «vacías» se comprueban otra vez justo antes: si ahora tienen algo, no se tocan.
        var paths = marked.Where(i => !i.Item.IsDirectory || IsStillEmpty(i.Item.Path)).Select(i => i.Item.Path).ToList();
        var removed = new HashSet<string>(RecycleBin.Send(paths), StringComparer.OrdinalIgnoreCase);
        long freed = marked.Where(i => removed.Contains(i.Item.Path)).Sum(i => i.Item.Size);

        foreach (var group in Groups.ToList())
        {
            group.Remove(removed);
            if (group.Items.Count == 0) Groups.Remove(group);
        }
        if (SelectedGroup is null || !Groups.Contains(SelectedGroup)) SelectedGroup = Groups.FirstOrDefault();
        RaiseTotals();

        Status = L.F("clean_freed", removed.Count, SizeFormatter.Format(freed));
        if (removed.Count < marked.Count)
            Dialogs.Info(L.F("clean_some_failed", marked.Count - removed.Count));
    }

    private static bool IsStillEmpty(string folder)
    {
        try { return Directory.Exists(folder) && !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void OpenLocation()
    {
        if (SelectedItem is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{SelectedItem.Item.Path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    public void OnLanguageChanged()
    {
        foreach (var group in Groups) group.Refresh();
        RaiseTotals();
    }
}

/// <summary>Una categoría de la limpieza (duplicados, temporales…).</summary>
public sealed class CleanupGroupViewModel : ObservableObject
{
    private readonly Action _changed;

    public CleanupGroupViewModel(CleanupKind kind, IEnumerable<CleanupItemViewModel> items, Action changed)
    {
        Kind = kind;
        _changed = changed;
        Items = new ObservableCollection<CleanupItemViewModel>(items);
        foreach (var item in Items) item.Changed += Refresh;
    }

    public CleanupKind Kind { get; }
    public ObservableCollection<CleanupItemViewModel> Items { get; }

    public string Icon => Kind switch
    {
        CleanupKind.Duplicates => "👯",
        CleanupKind.Temporary => "🗑",
        CleanupKind.PartialDownloads => "⏳",
        CleanupKind.Extracted => "📦",
        CleanupKind.Installers => "💿",
        CleanupKind.OldLarge => "🐘",
        _ => "📂",
    };

    private (string Title, string Description) Keys => Kind switch
    {
        CleanupKind.Duplicates => ("clean_k_dups", "clean_kd_dups"),
        CleanupKind.Temporary => ("clean_k_temp", "clean_kd_temp"),
        CleanupKind.PartialDownloads => ("clean_k_partial", "clean_kd_partial"),
        CleanupKind.Extracted => ("clean_k_extracted", "clean_kd_extracted"),
        CleanupKind.Installers => ("clean_k_installers", "clean_kd_installers"),
        CleanupKind.OldLarge => ("clean_k_old", "clean_kd_old"),
        _ => ("clean_k_empty", "clean_kd_empty"),
    };

    public string Title => L.T(Keys.Title);
    public string Description => L.T(Keys.Description);

    public string Info
    {
        get
        {
            int marked = Items.Count(i => i.IsChecked);
            return L.F("clean_group_info", Items.Count, SizeFormatter.Format(Items.Sum(i => i.Item.Size)), marked);
        }
    }

    public void Remove(HashSet<string> removed)
    {
        foreach (var item in Items.Where(i => removed.Contains(i.Item.Path)).ToList()) Items.Remove(item);
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(Info));
    }

    internal void NotifyChanged() => _changed();
}

/// <summary>Un archivo o carpeta propuesto para borrar.</summary>
public sealed class CleanupItemViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public CleanupItemViewModel(CleanupItem item, string root, Action changed)
    {
        Item = item;
        _changed = changed;
        _isChecked = item.Recommended;
        string folder = Path.GetRelativePath(root, Path.GetDirectoryName(item.Path) ?? root);
        Folder = folder == "." ? "" : folder;
    }

    public CleanupItem Item { get; }
    public event Action? Changed;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!SetProperty(ref _isChecked, value)) return;
            Changed?.Invoke();
            _changed();
        }
    }

    /// <summary>Cambia la marca sin avisar uno a uno (para «marcar todo»).</summary>
    public void SetChecked(bool value)
    {
        if (_isChecked == value) return;
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }

    public string Name => Path.GetFileName(Item.Path);
    public string Folder { get; }
    public string Icon => Item.IsDirectory ? "📁" : "📄";
    public string SizeText => Item.IsDirectory ? "" : SizeFormatter.Format(Item.Size);
    public string ModifiedText => Item.Modified == DateTime.MinValue ? "" : Item.Modified.ToString("d", CultureInfo.CurrentCulture);
    public string Reason => Item.Reason;
    public string RecommendedText => Item.Recommended ? "✔" : "";
}
