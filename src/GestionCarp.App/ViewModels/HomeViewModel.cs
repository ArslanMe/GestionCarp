using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Rename;

namespace GestionCarp.App.ViewModels;

/// <summary>Una línea de una tarjeta del inicio, con lo que pasa al hacer clic.</summary>
public sealed record HomeItem(string Icon, string Title, string Detail, ICommand? Command = null, double Fraction = -1,
    System.Windows.Media.Brush? Color = null, bool Warning = false)
{
    public bool HasBar => Fraction >= 0;
}

/// <summary>
/// Panel de inicio: un vistazo a todo al abrir la app (espacio de los discos, carpetas recientes, búsquedas,
/// copias de seguridad, vigilancia, etiquetas y últimas operaciones) con accesos directos.
/// </summary>
public sealed class HomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly RenameService _service;
    private string _quickSearch = "";
    private IReadOnlyList<HomeItem> _drives = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _recent = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _favorites = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _backups = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _watch = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _tags = Array.Empty<HomeItem>();
    private IReadOnlyList<HomeItem> _history = Array.Empty<HomeItem>();
    private string _watchStatus = "";

    public HomeViewModel(MainViewModel main, RenameService service)
    {
        _main = main;
        _service = service;
        QuickSearchCommand = new RelayCommand(() =>
        {
            _main.SelectedTab = MainViewModel.TabSearch;
            _main.Search.Apply(QuickSearch);
            QuickSearch = "";
        }, () => QuickSearch.Trim().Length > 0);
        BrowseCommand = new RelayCommand(() => { _main.SelectedTab = MainViewModel.TabExplorer; Run(_main.Explorer.BrowseCommand); });
        UndoCommand = new RelayCommand(() => { _service.UndoWithConfirmation(); Refresh(); }, () => _service.CanUndo);
        GoCommand = new RelayCommand(p => { if (p is string s && int.TryParse(s, out int tab)) _main.SelectedTab = tab; });
        TagService.Store.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshTags);
    }

    public ICommand QuickSearchCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand GoCommand { get; }

    public string QuickSearch { get => _quickSearch; set => SetProperty(ref _quickSearch, value ?? ""); }

    public string Greeting => L.T(DateTime.Now.Hour switch { < 6 => "home_hello_night", < 13 => "home_hello_morning", < 20 => "home_hello_afternoon", _ => "home_hello_night" });
    public string Today => DateTime.Now.ToString("D", Loc.Current.Culture);

    public IReadOnlyList<HomeItem> Drives { get => _drives; private set => SetProperty(ref _drives, value); }
    public IReadOnlyList<HomeItem> Recent { get => _recent; private set => SetProperty(ref _recent, value); }
    public IReadOnlyList<HomeItem> Favorites { get => _favorites; private set => SetProperty(ref _favorites, value); }
    public IReadOnlyList<HomeItem> Backups { get => _backups; private set => SetProperty(ref _backups, value); }
    public IReadOnlyList<HomeItem> WatchItems { get => _watch; private set => SetProperty(ref _watch, value); }
    public IReadOnlyList<HomeItem> Tags { get => _tags; private set => SetProperty(ref _tags, value); }
    public IReadOnlyList<HomeItem> History { get => _history; private set => SetProperty(ref _history, value); }
    public string WatchStatus { get => _watchStatus; private set => SetProperty(ref _watchStatus, value); }

    private static void Run(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    private ICommand Explore(string folder) => new RelayCommand(() =>
    {
        _main.Explorer.RootPath = folder;
        _ = _main.Explorer.ScanAsync();
        _main.SelectedTab = MainViewModel.TabExplorer;
    });

    private ICommand SearchFor(string query, bool? matchPath = null) => new RelayCommand(() =>
    {
        _main.SelectedTab = MainViewModel.TabSearch;
        _main.Search.Apply(query, matchPath);
    });

    /// <summary>Se recalcula al abrir la pestaña (es rápido: no recorre carpetas).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(Today));
        RefreshDrives();
        Recent = App.Settings.RecentFolders.Where(Directory.Exists)
            .Select(f => new HomeItem("📁", Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } n ? n : f, f, Explore(f)))
            .ToList();
        Favorites = _main.Search.Favorites.Take(6).Select(f => new HomeItem("⭐", f.Name, f.Query, SearchFor(f.Query, f.MatchPath))).ToList();
        Backups = _main.Backup.Jobs.Select(j => new HomeItem(j.StateIcon, j.Name, j.LastText, new RelayCommand(() =>
        {
            _main.Backup.Selected = j;
            _main.SelectedTab = MainViewModel.TabBackup;
        }))).ToList();
        WatchStatus = _main.Watch.Status;
        WatchItems = _main.Watch.Log.Take(5).Select(e => new HomeItem(e.IsError ? "⚠" : "✔", e.File.Length > 0 ? e.File : e.Rule,
            e.Time.ToString("t", Loc.Current.Culture) + " · " + e.Result, null, -1, null, e.IsError)).ToList();
        RefreshTags();
        History = _service.History.Batches.Reverse().Take(5)
            .Select(b => new HomeItem("↶", b.Description, b.Timestamp.ToString("g", Loc.Current.Culture))).ToList();
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshTags()
    {
        var counts = TagService.Store.CountByTag();
        Tags = TagService.Store.Definitions.Where(t => counts.GetValueOrDefault(t.Id) > 0)
            .Select(t => new HomeItem("", t.DisplayName, L.F("home_tag_count", counts[t.Id]), SearchFor("tag:" + t.Id), -1, TagService.BrushFor(t.Id)))
            .ToList();
    }

    private void RefreshDrives()
    {
        var list = new List<HomeItem>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network) || drive.TotalSize <= 0) continue;
                    double used = 1 - (double)drive.AvailableFreeSpace / drive.TotalSize;
                    // Aviso con menos del 10 % libre (o menos de 5 GB en discos grandes).
                    bool low = drive.AvailableFreeSpace < drive.TotalSize / 10 || drive.AvailableFreeSpace < 5L * 1024 * 1024 * 1024 && drive.TotalSize > 64L * 1024 * 1024 * 1024;
                    string name = (drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : L.T(drive.DriveType == DriveType.Removable ? "home_drive_usb" : "home_drive"))
                                  + $" ({drive.Name.TrimEnd('\\', '/')})";
                    string detail = L.F("home_drive_free", SizeFormatter.Format(drive.AvailableFreeSpace), SizeFormatter.Format(drive.TotalSize));
                    list.Add(new HomeItem(drive.DriveType == DriveType.Removable ? "🔌" : drive.DriveType == DriveType.Network ? "🌐" : "💽",
                        name, detail, Explore(drive.RootDirectory.FullName), used, null, low));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Drives = list;
    }
}
