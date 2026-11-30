using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using GestionCarp.Core.Localization;
using GestionCarp.Desktop.Infrastructure;

namespace GestionCarp.Desktop;

public partial class App : Application
{
    public static DesktopSettings Settings { get; private set; } = new();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Settings = DesktopSettings.Load();
        Loc.Current.Language = Loc.FromCode(string.IsNullOrEmpty(Settings.Language) ? null : Settings.Language);
        Loc.Current.ApplyCulture();
        ApplyTheme(Settings.Theme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? System.Array.Empty<string>();
            var window = new MainWindow(args);
            desktop.MainWindow = window;
            // La app se cierra cuando se pide (Salir), no al esconder la ventana en la bandeja.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += (_, _) => { window.SaveState(); DesktopIntegration.HideTray(); };
            DesktopIntegration.RefreshAutostart();
            // Al iniciar con la sesión («--bandeja») la ventana empieza escondida.
            // (Avalonia muestra la ventana principal al arrancar; se esconde en cuanto se abre.)
            if (System.Array.IndexOf(args, DesktopIntegration.TrayArgument) >= 0 && window.HasBackgroundWork)
            {
                void HideOnce(object? s, System.EventArgs e) { window.Opened -= HideOnce; window.HideToTray(); }
                window.Opened += HideOnce;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>"system", "light" o "dark".</summary>
    public static void ApplyTheme(string theme)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }
}
