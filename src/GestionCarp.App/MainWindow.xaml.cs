using System;
using System.ComponentModel;
using System.Windows;
using GestionCarp.App.Services;
using GestionCarp.App.ViewModels;

namespace GestionCarp.App;

public partial class MainWindow : Window
{
    private const double PreferredWidth = 1240;
    private const double PreferredHeight = 780;
    private const double ScreenMargin = 24;

    private readonly MainViewModel _viewModel = new();
    private readonly string[] _startupArgs;

    public MainWindow() : this(Array.Empty<string>()) { }

    public MainWindow(string[] startupArgs)
    {
        _startupArgs = startupArgs;
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.FocusSearchRequested += OnFocusSearchRequested;
        PlaceOnScreen();
    }

    /// <summary>Ctrl+F / F3: filtro de la pestaña actual (Explorador y Renombrador) o la pestaña Buscar.</summary>
    private void OnFocusSearchRequested(object? sender, int tab)
    {
        if (tab == MainViewModel.TabExplorer) { ExplorerTab.FocusFilter(); return; }
        if (tab == MainViewModel.TabRename) { RenamerTab.FocusFilter(); return; }
        _viewModel.SelectedTab = MainViewModel.TabSearch;
        Dispatcher.BeginInvoke(SearchTab.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Argumentos recibidos al abrir (o desde otra copia): «--renombrar ruta», «--explorar ruta»...</summary>
    public void HandleArguments(string[] args)
    {
        if (args.Length == 1 && args[0] == TrayService.TrayArgument) return; // otro arranque con Windows: no molestar
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;  // traerla al frente aunque Windows no lo permita directamente
        Topmost = false;
        Focus();
        _viewModel.HandleArguments(args);
    }

    /// <summary>
    /// Restaura la última posición si sigue siendo visible; si no, ajusta la ventana al área de trabajo
    /// (pantalla menos la barra de tareas) para que la barra de título y sus botones siempre se vean.
    /// </summary>
    private void PlaceOnScreen()
    {
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);

        var s = App.Settings;
        if (s.WindowLeft is double left && s.WindowTop is double top && s.WindowWidth is double width && s.WindowHeight is double height
            && IsVisibleOnScreens(left, top, width, height))
        {
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
            Left = left;
            Top = top;
        }
        else
        {
            Width = Math.Max(MinWidth, Math.Min(PreferredWidth, work.Width - ScreenMargin * 2));
            Height = Math.Max(MinHeight, Math.Min(PreferredHeight, work.Height - ScreenMargin * 2));
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
        }

        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>La barra de título debe quedar dentro del escritorio (contando todos los monitores).</summary>
    private static bool IsVisibleOnScreens(double left, double top, double width, double height)
    {
        double screenLeft = SystemParameters.VirtualScreenLeft;
        double screenTop = SystemParameters.VirtualScreenTop;
        double screenRight = screenLeft + SystemParameters.VirtualScreenWidth;
        double screenBottom = screenTop + SystemParameters.VirtualScreenHeight;
        return width >= 400 && height >= 300
               && top >= screenTop && top + 40 <= screenBottom
               && left + 200 <= screenRight && left + width - 200 >= screenLeft;
    }

    private bool _trayHintShown;

    /// <summary>Con carpetas vigiladas, cerrar la ventana la oculta en la bandeja (salvo que se pida salir).</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!TrayService.IsExiting && App.Settings.WatchKeepInTray && (_viewModel.Watch.HasActiveRules || _viewModel.Backup.HasAutomaticJobs))
        {
            try
            {
                e.Cancel = true;
                SaveWindowPlacement();
                HideToTray();
                return;
            }
            catch (InvalidOperationException)
            {
                // La aplicación ya se está cerrando (Application.Shutdown): no se puede esconder, se cierra sin más.
                e.Cancel = false;
            }
        }
        SaveWindowPlacement();
        SearchIndexService.SaveIfNeeded();
        TrayService.Dispose();
    }

    /// <summary>Oculta la ventana y deja el icono junto al reloj.</summary>
    public void HideToTray()
    {
        TrayService.Show(this, () => _viewModel.Watch.IsPaused);
        Hide();
        SearchIndexService.SaveIfNeeded();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            TrayService.Notify("GestionCarp", GestionCarp.Core.Localization.L.T("tray_hint"));
        }
    }

    private void SaveWindowPlacement()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        var s = App.Settings;
        if (!bounds.IsEmpty)
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.Save();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var args = Array.FindAll(_startupArgs, a => a != TrayService.TrayArgument);
        if (args.Length > 0) _viewModel.HandleArguments(args);
        if (App.Settings.CheckUpdatesOnStartup)
            await Updater.CheckAsync(silent: true);
    }
}
