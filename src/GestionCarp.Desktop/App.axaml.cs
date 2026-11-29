using System.Linq;
using Avalonia;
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
            var window = new MainWindow(desktop.Args ?? System.Array.Empty<string>());
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => window.SaveState();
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
