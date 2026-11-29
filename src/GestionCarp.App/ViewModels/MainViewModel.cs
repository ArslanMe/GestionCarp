using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.App.Views;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Updates;

namespace GestionCarp.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private int _selectedTab;
    private readonly RenameService _service;

    public MainViewModel()
    {
        string historyPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "historial.json");
        var service = _service = new RenameService(new UndoHistory(historyPath));
        TagService.Initialize(service);

        Renamer = new RenamerViewModel(service);
        Subtitles = new SubtitlesViewModel(service);
        Structure = new StructureViewModel(service);
        Compare = new CompareViewModel(service);
        Duplicates = new DuplicatesViewModel();
        Organize = new OrganizeViewModel(service);
        Cleanup = new CleanupViewModel();
        Backup = new BackupViewModel();
        Watch = new WatchViewModel(service, folder => { Cleanup.Start(folder); SelectedTab = TabCleanup; });
        Explorer = new ExplorerViewModel(
            sendToRenamer: paths =>
            {
                Renamer.AddPaths(paths);
                SelectedTab = TabRename;
            },
            sendToSubtitles: folder =>
            {
                Subtitles.FolderPath = folder;
                Subtitles.Analyze();
                SelectedTab = TabSubtitles;
            },
            sendToStructure: (text, destination) =>
            {
                Structure.LoadTemplate(text, destination);
                SelectedTab = TabStructure;
            },
            sendToCleanup: folder =>
            {
                Cleanup.Start(folder);
                SelectedTab = TabCleanup;
            });

        Search = new SearchViewModel(
            sendToRenamer: paths => { Renamer.AddPaths(paths); SelectedTab = TabRename; },
            exploreFolder: folder => { Explorer.RootPath = folder; _ = Explorer.ScanAsync(); SelectedTab = TabExplorer; });

        Home = new HomeViewModel(this, service);
        Application.Current?.Dispatcher.BeginInvoke(Home.Refresh, System.Windows.Threading.DispatcherPriority.Background);
        ExitCommand = new RelayCommand(TrayService.Exit);
        GoToTabCommand = new RelayCommand(p => { if (int.TryParse(p as string, out int tab)) SelectedTab = tab; });
        FocusSearchCommand = new RelayCommand(() => FocusSearchRequested?.Invoke(this, SelectedTab));
        OpenFolderCommand = new RelayCommand(() => Run(SelectedTab switch
        {
            TabExplorer => Explorer.BrowseCommand,
            TabRename => Renamer.AddFolderCommand,
            TabSubtitles => Subtitles.BrowseCommand,
            TabStructure => Structure.BrowseCommand,
            TabCompare => Compare.BrowseLeftCommand,
            TabDuplicates => Duplicates.AddFolderCommand,
            TabOrganize => Organize.BrowseCommand,
            TabWatch => Watch.AddCommand,
            TabCleanup => Cleanup.BrowseCommand,
            TabBackup => Backup.AddCommand,
            TabHome => Explorer.BrowseCommand,
            _ => Search.LocationsCommand,
        }));
        RefreshCommand = new RelayCommand(() =>
        {
            if (SelectedTab == TabHome) Home.Refresh();
            else if (SelectedTab == TabRename) Renamer.Refresh();
            else if (SelectedTab == TabStructure) Structure.Refresh();
            else Run(SelectedTab switch
            {
                TabExplorer => Explorer.ScanCommand,
                TabSubtitles => Subtitles.AnalyzeCommand,
                TabCompare => Compare.CompareCommand,
                TabDuplicates => Duplicates.SearchCommand,
                TabOrganize => Organize.AnalyzeCommand,
                TabCleanup => Cleanup.AnalyzeCommand,
                _ => Search.ReindexCommand,
            });
        });
        PrimaryActionCommand = new RelayCommand(() => Run(SelectedTab switch
        {
            TabRename => Renamer.RenameCommand,
            TabSubtitles => Subtitles.ApplyCommand,
            TabStructure => Structure.CreateCommand,
            TabCompare => Compare.CompareCommand,
            TabDuplicates => Duplicates.SearchCommand,
            TabSearch => Search.OpenLocationCommand,
            TabOrganize => Organize.RunCommand,
            TabWatch => Watch.ProcessNowCommand,
            TabCleanup => Cleanup.DeleteCommand,
            TabBackup => Backup.RunCommand,
            _ => Explorer.ScanCommand,
        }, SelectedTab == TabSearch ? Search.Selected : null));
        UndoCommand = new RelayCommand(() => _service.UndoWithConfirmation(), () => _service.CanUndo);
        ShortcutsCommand = new RelayCommand(() => HelpService.Open("atajos"));
        SetLanguageCommand = new RelayCommand(p => SetLanguage(p as string));
        SetThemeCommand = new RelayCommand(p => SetTheme(p as string));
        ThemeService.ThemeChanged += (_, _) => RaiseThemeProperties();
        CheckUpdatesCommand = new RelayCommand(() => _ = Updater.CheckAsync(silent: false));
        OpenGitHubCommand = new RelayCommand(() => AppInfo.OpenUrl(UpdateChecker.RepositoryUrl));
        AboutCommand = new RelayCommand(ShowAbout);
        HelpCommand = new RelayCommand(() => HelpService.Open(SelectedTab switch
        {
            TabExplorer => "explorador",
            TabRename => "renombrar",
            TabSubtitles => "subtitulos",
            TabStructure => "crear",
            TabCompare => "comparar",
            TabDuplicates => "duplicados",
            TabSearch => "buscar",
            TabOrganize => "organizar",
            TabWatch => "vigilar",
            TabCleanup => "limpiar",
            TabBackup => "copias",
            TabHome => "inicio",
            _ => "inicio",
        }));

        Loc.Current.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsSpanish));
            OnPropertyChanged(nameof(IsEnglish));
            OnPropertyChanged(nameof(IsPortuguese));
            Explorer.OnLanguageChanged();
            Renamer.OnLanguageChanged();
            Subtitles.OnLanguageChanged();
            Structure.OnLanguageChanged();
            Compare.OnLanguageChanged();
            Duplicates.OnLanguageChanged();
            Search.OnLanguageChanged();
            Organize.OnLanguageChanged();
            Watch.OnLanguageChanged();
            Cleanup.OnLanguageChanged();
            Backup.OnLanguageChanged();
            Home.Refresh();
            App.RefreshShellIntegration();
        };
    }

    public ExplorerViewModel Explorer { get; }
    public RenamerViewModel Renamer { get; }
    public SubtitlesViewModel Subtitles { get; }
    public StructureViewModel Structure { get; }
    public CompareViewModel Compare { get; }
    public DuplicatesViewModel Duplicates { get; }
    public SearchViewModel Search { get; }
    public OrganizeViewModel Organize { get; }
    public WatchViewModel Watch { get; }
    public CleanupViewModel Cleanup { get; }
    public BackupViewModel Backup { get; }
    public HomeViewModel Home { get; }

    // Posición de cada pestaña. Inicio es la primera (Alt+Inicio); Ctrl+1 … Ctrl+0 van del Explorador a Limpiar.
    public const int TabHome = 0, TabExplorer = 1, TabRename = 2, TabSubtitles = 3, TabStructure = 4, TabCompare = 5, TabDuplicates = 6,
        TabSearch = 7, TabOrganize = 8, TabWatch = 9, TabCleanup = 10, TabBackup = 11;

    public ICommand ExitCommand { get; }
    public ICommand SetLanguageCommand { get; }
    public ICommand SetThemeCommand { get; }

    public bool IsThemeSystem => ThemeService.Choice == ThemeChoice.System;
    public bool IsThemeLight => ThemeService.Choice == ThemeChoice.Light;
    public bool IsThemeDark => ThemeService.Choice == ThemeChoice.Dark;

    private void SetTheme(string? value)
    {
        var choice = ThemeService.Parse(value);
        App.Settings.Theme = ThemeService.ToSetting(choice);
        App.Settings.Save();
        ThemeService.Apply(choice);
        RaiseThemeProperties();
    }

    private void RaiseThemeProperties()
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
    }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand OpenGitHubCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand HelpCommand { get; }
    public ICommand GoToTabCommand { get; }
    public ICommand FocusSearchCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand PrimaryActionCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand ShortcutsCommand { get; }

    /// <summary>Ctrl+F / F3: la ventana pone el foco en el buscador de la pestaña (indica cuál).</summary>
    public event EventHandler<int>? FocusSearchRequested;

    private static void Run(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter)) command.Execute(parameter);
    }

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

    public bool IsSpanish => Loc.Current.Language == AppLanguage.Spanish;
    public bool IsEnglish => Loc.Current.Language == AppLanguage.English;
    public bool IsPortuguese => Loc.Current.Language == AppLanguage.Portuguese;

    public bool CheckUpdatesOnStartup
    {
        get => App.Settings.CheckUpdatesOnStartup;
        set
        {
            App.Settings.CheckUpdatesOnStartup = value;
            App.Settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Activa o quita «GestionCarp» del menú contextual del Explorador de Windows.</summary>
    public bool ExplorerMenu
    {
        get => App.Settings.ExplorerMenu;
        set
        {
            try
            {
                if (value) ShellIntegration.Install();
                else ShellIntegration.Uninstall();
                App.Settings.ExplorerMenu = value;
                App.Settings.Save();
                if (value) Dialogs.Info(L.T("shell_installed"));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or IOException)
            {
                Dialogs.Error(L.F("shell_failed", ex.Message));
            }
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Atiende los argumentos de línea de comandos (menú contextual del Explorador o arrastrar sobre el .exe):
    /// «--explorar ruta», «--renombrar rutas…», «--subtitulos», «--comparar», «--duplicados», «--crear», o solo rutas.
    /// </summary>
    public void HandleArguments(string[] args)
    {
        if (args.Length == 0) return;
        string verb = args[0].StartsWith("--", StringComparison.Ordinal) ? args[0][2..].ToLowerInvariant() : "explorar";
        var paths = (args[0].StartsWith("--", StringComparison.Ordinal) ? args.Skip(1) : args)
            .Select(p => p.Trim().Trim('"'))
            .Where(p => p.Length > 0 && (Directory.Exists(p) || File.Exists(p)))
            .ToList();
        if (paths.Count == 0) return;
        string folder = Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]) ?? paths[0];

        switch (verb)
        {
            case "renombrar":
                Renamer.AddPaths(paths);
                SelectedTab = TabRename;
                break;
            case "subtitulos":
                Subtitles.FolderPath = folder;
                Subtitles.Analyze();
                SelectedTab = TabSubtitles;
                break;
            case "crear":
                Structure.Destination = folder;
                SelectedTab = TabStructure;
                break;
            case "comparar":
                Compare.AddFolder(folder);
                SelectedTab = TabCompare;
                break;
            case "organizar":
                Organize.Source = folder;
                _ = Organize.AnalyzeAsync();
                SelectedTab = TabOrganize;
                break;
            case "duplicados":
                foreach (var p in paths.Where(Directory.Exists)) Duplicates.AddFolder(p, search: false);
                _ = Duplicates.SearchAsync();
                SelectedTab = TabDuplicates;
                break;
            default:
                Explorer.RootPath = folder;
                _ = Explorer.ScanAsync();
                SelectedTab = TabExplorer;
                break;
        }
    }

    private void SetLanguage(string? code)
    {
        var language = Loc.FromCode(code);
        App.Settings.Language = Loc.Code(language);
        App.Settings.Save();
        Loc.Current.Language = language;
        // Por si se pulsó el idioma que ya estaba (el menú desmarca la casilla al hacer clic).
        OnPropertyChanged(nameof(IsSpanish));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsPortuguese));
    }

    private static void ShowAbout()
    {
        var window = new AboutWindow();
        if (Application.Current.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
        window.ShowDialog();
    }
}
