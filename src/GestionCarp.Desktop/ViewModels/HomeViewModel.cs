using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

/// <summary>Una línea clicable de una tarjeta del inicio.</summary>
public sealed record HomeItem(string Icon, string Title, string Detail, ICommand? Command = null, double Fraction = -1, bool Warning = false)
{
    public bool HasBar => Fraction >= 0;
}

/// <summary>Panel de inicio: discos, carpetas recientes, búsqueda rápida, favoritas y últimas operaciones.</summary>
public sealed class HomeViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private string _quickSearch = "";
    private IReadOnlyList<HomeItem> _drives = Array.Empty<HomeItem>(), _recent = Array.Empty<HomeItem>(),
        _favorites = Array.Empty<HomeItem>(), _history = Array.Empty<HomeItem>();

    public HomeViewModel(MainWindowViewModel main)
    {
        _main = main;
        QuickSearchCommand = new RelayCommand(() =>
        {
            _main.SelectedTab = MainWindowViewModel.TabSearch;
            _main.Search.Apply(QuickSearch);
            QuickSearch = "";
        }, () => QuickSearch.Trim().Length > 0);
        BrowseCommand = new RelayCommand(() => { _main.SelectedTab = MainWindowViewModel.TabExplorer; _main.Explorer.BrowseCommand.Execute(null); });
    }

    public ICommand QuickSearchCommand { get; }
    public ICommand BrowseCommand { get; }

    public string QuickSearch { get => _quickSearch; set { if (SetProperty(ref _quickSearch, value ?? "")) RelayCommand.RefreshAll(); } }
    public string Greeting => L.T(DateTime.Now.Hour switch { < 6 => "home_hello_night", < 13 => "home_hello_morning", < 20 => "home_hello_afternoon", _ => "home_hello_night" });
    public string Today => DateTime.Now.ToString("D", Loc.Current.Culture);
    public IReadOnlyList<HomeItem> Drives { get => _drives; private set => SetProperty(ref _drives, value); }
    public IReadOnlyList<HomeItem> Recent { get => _recent; private set => SetProperty(ref _recent, value); }
    public IReadOnlyList<HomeItem> Favorites { get => _favorites; private set => SetProperty(ref _favorites, value); }
    public IReadOnlyList<HomeItem> History { get => _history; private set => SetProperty(ref _history, value); }

    private ICommand Explore(string folder) => new RelayCommand(() =>
    {
        _main.Explorer.RootPath = folder;
        _ = _main.Explorer.ScanAsync();
        _main.SelectedTab = MainWindowViewModel.TabExplorer;
    });

    public void Refresh()
    {
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(Today));
        Drives = DesktopDrives.List().Select(d => new HomeItem(d.Removable ? "🔌" : "💽", d.Name,
            L.F("home_drive_free", SizeFormatter.Format(d.Free), SizeFormatter.Format(d.Total)), Explore(d.Root),
            1 - (double)d.Free / d.Total, d.Free < d.Total / 10)).ToList();
        Recent = App.Settings.RecentFolders.Where(Directory.Exists)
            .Select(f => new HomeItem("📁", Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } n ? n : f, f, Explore(f))).ToList();
        Favorites = _main.Search.Favorites.Take(6).Select(f => new HomeItem("⭐", f.Name, f.Query, new RelayCommand(() =>
        {
            _main.SelectedTab = MainWindowViewModel.TabSearch;
            _main.Search.Apply(f.Query, f.MatchPath);
        }))).ToList();
        History = _main.Renamer.History.Batches.Reverse().Take(5)
            .Select(b => new HomeItem("↶", b.Description, b.Timestamp.ToString("g", Loc.Current.Culture))).ToList();
    }
}

/// <summary>Discos y particiones que le interesan al usuario (sin los sistemas de archivos virtuales de Linux).</summary>
public static class DesktopDrives
{
    public sealed record Drive(string Root, string Name, long Total, long Free, bool Removable)
    {
        /// <summary>Nombre del disco para reconocerlo (la etiqueta; en Linux, el nombre de su punto de montaje).</summary>
        public string Label => Name[..Name.LastIndexOf(" (", StringComparison.Ordinal)];
    }

    private static readonly string[] HiddenPrefixes = { "/proc", "/sys", "/dev", "/run/user", "/run/lock", "/snap", "/boot", "/var/lib", "/tmp" };

    public static List<Drive> List()
    {
        var list = new List<Drive>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.TotalSize <= 0 || d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                    string root = d.RootDirectory.FullName;
                    if (!OperatingSystem.IsWindows())
                    {
                        if (HiddenPrefixes.Any(p => root.StartsWith(p, StringComparison.Ordinal)) || root.Contains("/docker/")) continue;
                        if (d.DriveFormat is "tmpfs" or "devtmpfs" or "squashfs" or "overlay" or "efivarfs" or "fuse.portal") continue;
                    }
                    if (list.Any(x => x.Total == d.TotalSize && x.Free == d.AvailableFreeSpace)) continue; // la misma partición montada dos veces
                    bool removable = d.DriveType == DriveType.Removable || root.StartsWith("/media/", StringComparison.Ordinal) || root.StartsWith("/run/media/", StringComparison.Ordinal);
                    string label = d.VolumeLabel is { Length: > 0 } v && v != root ? v
                        : root == "/" ? L.T("ddrive_system") : Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) is { Length: > 0 } n ? n : root;
                    list.Add(new Drive(root, $"{label} ({root.TrimEnd('\\')})", d.TotalSize, d.AvailableFreeSpace, removable));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }
}
