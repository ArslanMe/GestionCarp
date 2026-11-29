using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace GestionCarp.App.Services;

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Cambia entre tema claro y oscuro sin reiniciar: sustituye el diccionario de colores de la aplicación
/// (todas las vistas usan DynamicResource) y oscurece también la barra de título de Windows.
/// </summary>
public static class ThemeService
{
    private const string LightSource = "pack://application:,,,/Themes/Light.xaml";
    private const string DarkSource = "pack://application:,,,/Themes/Dark.xaml";
    private static bool _initialized;

    public static ThemeChoice Choice { get; private set; } = ThemeChoice.System;
    public static bool IsDark { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static ThemeChoice Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "light" => ThemeChoice.Light,
        "dark" => ThemeChoice.Dark,
        _ => ThemeChoice.System,
    };

    public static string ToSetting(ThemeChoice choice) => choice switch
    {
        ThemeChoice.Light => "light",
        ThemeChoice.Dark => "dark",
        _ => "system",
    };

    public static void Initialize(ThemeChoice choice)
    {
        if (!_initialized)
        {
            _initialized = true;
            // Cualquier ventana que se abra recibe la barra de título del tema actual.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => ApplyTitleBar((Window)sender)));
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        Apply(choice);
    }

    public static void Apply(ThemeChoice choice)
    {
        Choice = choice;
        bool dark = choice == ThemeChoice.Dark || (choice == ThemeChoice.System && SystemUsesDarkTheme());

        var resources = Application.Current.Resources.MergedDictionaries;
        var old = resources.FirstOrDefault(d => d.Source is not null &&
            (d.Source.OriginalString == LightSource || d.Source.OriginalString == DarkSource));
        if (old is null || IsDark != dark || old.Source.OriginalString != (dark ? DarkSource : LightSource))
        {
            var theme = new ResourceDictionary { Source = new Uri(dark ? DarkSource : LightSource, UriKind.Absolute) };
            if (old is not null) resources.Remove(old);
            resources.Insert(0, theme);
        }

        IsDark = dark;
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Windows guarda la preferencia «modo de las aplicaciones» en el registro.</summary>
    public static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Choice != ThemeChoice.System || e.Category != UserPreferenceCategory.General) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (SystemUsesDarkTheme() != IsDark) Apply(ThemeChoice.System);
        });
    }

    // ---------- Barra de título oscura (Windows 10 20H1+ y Windows 11) ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeOld = 19;
    private const uint SwpRefreshFrame = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020; // sin mover ni redimensionar

    public static void ApplyTitleBar(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeOld, ref value, sizeof(int));
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpRefreshFrame);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows antiguo: la barra de título se queda clara.
        }
    }
}
