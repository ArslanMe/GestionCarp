using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using GestionCarp.Core.Localization;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>
/// Integración con el escritorio de Linux: icono en la bandeja (para seguir vigilando y copiando con la ventana
/// cerrada), avisos con «notify-send» e inicio automático con la sesión (~/.config/autostart).
/// </summary>
public static class DesktopIntegration
{
    public const string TrayArgument = "--bandeja";
    private static TrayIcon? _tray;

    /// <summary>Se pidió salir de verdad (no solo esconder la ventana).</summary>
    public static bool IsExiting { get; set; }

    /// <summary>Pausar/reanudar la vigilancia desde el menú del icono.</summary>
    public static event Action? PauseToggled;

    public static Func<bool> IsPaused { get; set; } = () => false;

    // ---------- Bandeja ----------

    public static void ShowTray(Window window)
    {
        if (Application.Current is null) return;
        if (_tray is null)
        {
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://GestionCarp/Assets/app.png"))),
                ToolTipText = "GestionCarp",
            };
            _tray.Clicked += (_, _) => Restore(window);
            TrayIcon.SetIcons(Application.Current, new TrayIcons { _tray });
        }
        _tray.Menu = BuildMenu(window);
        _tray.IsVisible = true;
    }

    private static NativeMenu BuildMenu(Window window)
    {
        var open = new NativeMenuItem(L.T("tray_open"));
        open.Click += (_, _) => Restore(window);
        var pause = new NativeMenuItem(L.T(IsPaused() ? "tray_resume" : "tray_pause"));
        pause.Click += (_, _) => { PauseToggled?.Invoke(); if (_tray is not null) _tray.Menu = BuildMenu(window); };
        var exit = new NativeMenuItem(L.T("tray_exit"));
        exit.Click += (_, _) => Exit();
        return new NativeMenu { open, pause, new NativeMenuItemSeparator(), exit };
    }

    public static void HideTray()
    {
        if (_tray is not null) _tray.IsVisible = false;
    }

    public static void Restore(Window window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static void Exit()
    {
        IsExiting = true;
        HideTray();
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    // ---------- Avisos ----------

    /// <summary>Aviso del escritorio (en Linux con notify-send; si no está, no pasa nada).</summary>
    public static void Notify(string title, string text)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("notify-send", new[] { "--app-name=GestionCarp", "--icon=gestioncarp", title, text }) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    // ---------- Inicio automático ----------

    private static string AutostartFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "gestioncarp.desktop");

    public static bool AutostartSupported => OperatingSystem.IsLinux();

    /// <summary>Iniciar con la sesión (oculto en la bandeja).</summary>
    public static bool StartsWithSession
    {
        get => AutostartSupported && File.Exists(AutostartFile);
        set
        {
            if (!AutostartSupported) return;
            if (!value) { if (File.Exists(AutostartFile)) File.Delete(AutostartFile); return; }
            // En un AppImage la ruta buena es la del propio .AppImage, no la de su carpeta temporal.
            string exe = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? image : Environment.ProcessPath ?? "gestioncarp";
            Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
            File.WriteAllText(AutostartFile, string.Join('\n',
                "[Desktop Entry]", "Type=Application", "Name=GestionCarp", "Comment=GestionCarp", $"Exec=\"{exe}\" {TrayArgument}",
                "Icon=gestioncarp", "Terminal=false", "X-GNOME-Autostart-enabled=true", ""));
        }
    }

    /// <summary>Si la app cambió de sitio (nueva versión del AppImage), se actualiza la ruta del inicio automático.</summary>
    public static void RefreshAutostart()
    {
        try { if (StartsWithSession) StartsWithSession = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
