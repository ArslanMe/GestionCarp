using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GestionCarp.Desktop.Infrastructure;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel = new();

    public MainWindow() : this(Array.Empty<string>()) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        DataContext = _viewModel;
        RestoreBounds();
        KeyDown += OnKeyDown;
        Closing += OnClosing;
        DesktopIntegration.IsPaused = () => _viewModel.Watch.IsPaused;
        DesktopIntegration.PauseToggled += () => _viewModel.Watch.IsPaused = !_viewModel.Watch.IsPaused;
        Opened += async (_, _) => await HandleArgumentsAsync(args);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key is >= Key.D1 and <= Key.D9) { _viewModel.SelectedTab = e.Key - Key.D1 + 1; e.Handled = true; }
        else if (ctrl && e.Key == Key.D0) { _viewModel.SelectedTab = MainWindowViewModel.TabCleanup; e.Handled = true; }
        else if (ctrl && e.Key == Key.Z && FocusManager?.GetFocusedElement() is not TextBox) { _viewModel.UndoCommand.Execute(null); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { _viewModel.SelectedTab = MainWindowViewModel.TabSearch; Dispatcher.UIThread.Post(() => SearchTab.FocusSearch()); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Home) { _viewModel.SelectedTab = MainWindowViewModel.TabHome; e.Handled = true; }
        else if (e.Key == Key.F1) { _viewModel.HelpCommand.Execute(null); e.Handled = true; }
        else if (ctrl && e.Key == Key.Q) { Close(); e.Handled = true; }
    }

    /// <summary>«gestioncarp carpeta» abre la carpeta en el Explorador; «--captura archivo.png [pestaña]» guarda una imagen de la ventana.</summary>
    private async Task HandleArgumentsAsync(string[] args)
    {
        int capture = Array.IndexOf(args, "--captura");
        if (capture >= 0 && capture + 1 < args.Length)
        {
            if (capture + 2 < args.Length && int.TryParse(args[capture + 2], out int tab)) _viewModel.SelectedTab = tab;
            string? folder = args.FirstOrDefault(a => System.IO.Directory.Exists(a));
            if (folder is not null)
            {
                _viewModel.Explorer.RootPath = folder;
                await _viewModel.Explorer.ScanAsync();
                // Para la captura del renombrador: los archivos de la carpeta y el primer preset.
                _viewModel.Renamer.AddPaths(System.IO.Directory.GetFiles(folder, "*", System.IO.SearchOption.AllDirectories));
                _viewModel.Renamer.SelectedPreset = _viewModel.Renamer.Presets.FirstOrDefault();
                _viewModel.Subtitles.Folder = folder;
                _viewModel.Subtitles.AnalyzeCommand.Execute(null);
                _viewModel.Organize.Source = folder;
                _viewModel.Organize.IncludeSubfolders = true;
                await _viewModel.Organize.AnalyzeAsync();
                await _viewModel.Cleanup.AnalyzeAsyncFor(folder);
            }
            int search = Array.IndexOf(args, "--buscar");
            if (search >= 0 && search + 1 < args.Length)
            {
                await DesktopIndex.StartAsync();
                _viewModel.Search.Query = args[search + 1];
            }
            int order = Array.IndexOf(args, "--ordenar");
            if (order >= 0 && order + 1 < args.Length) _viewModel.Search.SortCommand.Execute(args[order + 1]);
            int panel = Array.IndexOf(args, "--panel");
            if (panel >= 0 && panel + 1 < args.Length && int.TryParse(args[panel + 1], out int p)) ExplorerTab.ShowPanel(p);
            await Task.Delay(1500);
            var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(this);
            bitmap.Save(args[capture + 1]);
            Close();
            return;
        }
        string? path = args.FirstOrDefault(a => System.IO.Directory.Exists(a));
        if (path is not null)
        {
            _viewModel.Explorer.RootPath = path;
            _viewModel.SelectedTab = MainWindowViewModel.TabExplorer;
            await _viewModel.Explorer.ScanAsync();
        }
    }

    /// <summary>Hay vigilancia o copias automáticas que deben seguir con la ventana cerrada.</summary>
    public bool HasBackgroundWork => _viewModel.Watch.HasActiveRules || _viewModel.Backup.HasAutomaticJobs;

    private bool _trayHintShown;

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!DesktopIntegration.IsExiting && App.Settings.KeepInTray && HasBackgroundWork)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        // Shutdown vuelve a cerrar las ventanas: solo se pide una vez.
        if (!DesktopIntegration.IsExiting) DesktopIntegration.Exit();
    }

    /// <summary>Esconde la ventana y deja el icono en la bandeja.</summary>
    public void HideToTray()
    {
        SaveState();
        DesktopIntegration.ShowTray(this);
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            DesktopIntegration.Notify("GestionCarp", GestionCarp.Core.Localization.L.T("tray_hint"));
        }
    }

    /// <summary>Tamaño, posición y si estaba maximizada, como se dejó (si la posición sigue dentro de una pantalla).</summary>
    private void RestoreBounds()
    {
        var s = App.Settings;
        if (s.WindowWidth is double w && s.WindowHeight is double h && w > 600 && h > 400)
        {
            Width = w;
            Height = h;
        }
        if (s.WindowX is int x && s.WindowY is int y)
        {
            Opened += (_, _) =>
            {
                var point = new Avalonia.PixelPoint(x, y);
                // Solo si la esquina queda en alguna pantalla (pudo desconectarse un monitor).
                if (Screens.All.Any(sc => sc.WorkingArea.Contains(point + new Avalonia.PixelPoint(40, 40))))
                    Position = point;
            };
            WindowStartupLocation = WindowStartupLocation.Manual;
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    public void SaveState()
    {
        var s = App.Settings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        // El tamaño y la posición «normales» (no los de maximizada ni minimizada).
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = Width;
            s.WindowHeight = Height;
            s.WindowX = Position.X;
            s.WindowY = Position.Y;
        }
        SearchTab.SaveLayout();
        s.Save();
    }
}
