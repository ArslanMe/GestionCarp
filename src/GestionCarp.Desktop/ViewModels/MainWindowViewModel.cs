using System;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Updates;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    // Las mismas posiciones que en la versión de Windows.
    public const int TabHome = 0, TabExplorer = 1, TabRename = 2, TabSubtitles = 3, TabStructure = 4, TabCompare = 5, TabDuplicates = 6,
        TabSearch = 7, TabOrganize = 8, TabWatch = 9, TabCleanup = 10, TabBackup = 11;
    private int _selectedTab;

    public MainWindowViewModel()
    {
        Explorer = new ExplorerViewModel();
        Renamer = new RenamerViewModel();
        Search = new SearchViewModel();
        Subtitles = new SubtitlesViewModel();
        Structure = new StructureViewModel();
        Compare = new CompareViewModel();
        Duplicates = new DuplicatesViewModel();
        Organize = new OrganizeViewModel();
        Watch = new WatchViewModel();
        Cleanup = new CleanupViewModel();
        Backup = new BackupViewModel();
        Home = new HomeViewModel(this);
        UndoCommand = new RelayCommand(async () =>
        {
            if (AppServices.History.Last is not { } last
                || !await Dialogs.ConfirmAsync(L.F("svc_undo", last.Description, last.Timestamp.ToString("g", Loc.Current.Culture)) + "?")) return;
            var result = AppServices.Undo();
            if (!result.Success) await Dialogs.ErrorAsync(result.Error ?? L.T("err_unknown"));
            Home.Refresh();
        }, () => AppServices.History.CanUndo);
        SetLanguageCommand = new RelayCommand(p =>
        {
            var language = Loc.FromCode(p as string);
            App.Settings.Language = Loc.Code(language);
            App.Settings.Save();
            Loc.Current.Language = language;
        });
        SetThemeCommand = new RelayCommand(p =>
        {
            App.Settings.Theme = p as string ?? "system";
            App.Settings.Save();
            App.ApplyTheme(App.Settings.Theme);
        });
        GoToTabCommand = new RelayCommand(p => { if (int.TryParse(p as string, out int t)) SelectedTab = t; });
        HelpCommand = new RelayCommand(() => HelpService.Open(SelectedTab switch
        {
            TabExplorer => "explorador", TabRename => "renombrar", TabSubtitles => "subtitulos", TabStructure => "crear", TabCompare => "comparar",
            TabDuplicates => "duplicados", TabSearch => "buscar", TabOrganize => "organizar", TabWatch => "vigilar", TabCleanup => "limpiar",
            TabBackup => "copias", _ => "inicio",
        }));
        ReleasesCommand = new RelayCommand(() => Platform.Open(UpdateChecker.RepositoryUrl + "/releases/latest"));
        AboutCommand = new RelayCommand(() => _ = Dialogs.InfoAsync(L.F("dabout", Version) + "\n\n" + L.T("dabout_preview")));
        ExitCommand = new RelayCommand(() => Dialogs.Owner?.Close());
        Loc.Current.LanguageChanged += (_, _) =>
        {
            Explorer.OnLanguageChanged();
            Renamer.OnLanguageChanged();
            Search.OnLanguageChanged();
            Organize.OnLanguageChanged();
            Watch.OnLanguageChanged();
            Cleanup.OnLanguageChanged();
            Backup.OnLanguageChanged();
            Home.Refresh();
            OnPropertyChanged(nameof(Title));
        };
        Explorer.Scanned += () => Home.Refresh();
        Home.Refresh();
    }

    public HomeViewModel Home { get; }
    public ExplorerViewModel Explorer { get; }
    public RenamerViewModel Renamer { get; }
    public SearchViewModel Search { get; }
    public SubtitlesViewModel Subtitles { get; }
    public StructureViewModel Structure { get; }
    public CompareViewModel Compare { get; }
    public DuplicatesViewModel Duplicates { get; }
    public OrganizeViewModel Organize { get; }
    public WatchViewModel Watch { get; }
    public CleanupViewModel Cleanup { get; }
    public BackupViewModel Backup { get; }
    public ICommand UndoCommand { get; }

    public ICommand SetLanguageCommand { get; }
    public ICommand SetThemeCommand { get; }
    public ICommand GoToTabCommand { get; }
    public ICommand HelpCommand { get; }
    public ICommand ReleasesCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand ExitCommand { get; }

    public static string Version => Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.1";
    public string Title => "GestionCarp " + Version;

    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!SetProperty(ref _selectedTab, value)) return;
            if (value == TabHome) Home.Refresh();
            if (value == TabSearch) Search.OnActivated();
            if (value == TabWatch) Watch.OnActivated();
        }
    }
}

/// <summary>Abre la guía de uso (la misma de Windows, incluida en el programa) en el navegador.</summary>
public static class HelpService
{
    public static void Open(string section)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GestionCarp.Help.guia.html");
            if (stream is null) return;
            string folder = Path.Combine(Path.GetTempPath(), "GestionCarp");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "guia.html");
            using (var output = File.Create(file)) stream.CopyTo(output);
            string lang = Loc.Code(Loc.Current.Language);
            Platform.Open(new Uri(file).AbsoluteUri + $"?lang={lang}#{lang}-{section}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = Dialogs.ErrorAsync(ex.Message);
        }
    }
}
