using System;
using System.Windows;
using System.Windows.Threading;
using GestionCarp.App.Services;
using GestionCarp.Core.Localization;

namespace GestionCarp.App;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandledException;
        // Al cerrar la sesión o apagar Windows se sale de verdad (no se esconde en la bandeja).
        SessionEnding += (_, _) => TrayService.IsExiting = true;
        var args = Updater.WaitForPreviousInstance(e.Args);

        // Si ya hay una ventana abierta, se le pasan los argumentos y esta copia se cierra.
        bool primary = SingleInstance.TryBecomePrimary();
        if (!primary && SingleInstance.SendToPrimary(args))
        {
            Shutdown();
            return;
        }

        Settings = AppSettings.Load();
        Loc.Current.Language = Loc.FromCode(string.IsNullOrEmpty(Settings.Language) ? null : Settings.Language);
        Loc.Current.ApplyCulture();
        ThemeService.Initialize(ThemeService.Parse(Settings.Theme));
        Updater.CleanupPreviousVersion();
        RefreshShellIntegration();

        base.OnStartup(e);

        var window = new MainWindow(args);
        MainWindow = window;
        TrayService.RefreshStartupPath();
        // Al arrancar con Windows («--bandeja») la ventana empieza oculta, vigilando desde la bandeja.
        if (Array.IndexOf(args, TrayService.TrayArgument) >= 0
            && (Settings.WatchRules.Exists(r => r.Enabled) || Settings.BackupJobs.Exists(j => j.Enabled && j.RunOnConnect)))
        {
            window.HideToTray();
        }
        else
        {
            window.Show();
        }

        if (primary)
            SingleInstance.StartListening(received => Dispatcher.BeginInvoke(() => window.HandleArguments(received)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TrayService.Dispose();
        base.OnExit(e);
    }

    /// <summary>Si el programa cambió de carpeta (o de idioma), actualiza el menú contextual.</summary>
    public static void RefreshShellIntegration()
    {
        if (!Settings.ExplorerMenu) return;
        try { ShellIntegration.Install(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException) { }
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(L.F("app_unexpected", e.Exception.Message), "GestionCarp", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
