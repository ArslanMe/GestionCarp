using System;
using System.IO;
using System.Windows;
using GestionCarp.Core.Localization;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace GestionCarp.App.Services;

/// <summary>
/// Icono en la bandeja del sistema (junto al reloj): permite cerrar la ventana y seguir vigilando carpetas,
/// y avisa con un globo cuando se procesan archivos.
/// </summary>
public static class TrayService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "GestionCarp";
    public const string TrayArgument = "--bandeja";

    private static Forms.NotifyIcon? _icon;

    /// <summary>Se pidió salir de verdad (no solo ocultar la ventana).</summary>
    public static bool IsExiting { get; set; }

    public static event Action? PauseToggled;

    public static void Show(Window window, Func<bool> isPaused)
    {
        if (_icon is not null)
        {
            _icon.Visible = true;
            return;
        }
        _icon = new Forms.NotifyIcon { Text = "GestionCarp", Visible = true };
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream is not null) _icon.Icon = new System.Drawing.Icon(stream);
        }
        catch (IOException) { }

        _icon.DoubleClick += (_, _) => Restore(window);
        _icon.ContextMenuStrip = new Forms.ContextMenuStrip();
        _icon.ContextMenuStrip.Opening += (_, _) =>
        {
            var menu = _icon.ContextMenuStrip!;
            menu.Items.Clear();
            menu.Items.Add(L.T("tray_open"), null, (_, _) => Restore(window));
            menu.Items.Add(L.T(isPaused() ? "tray_resume" : "tray_pause"), null, (_, _) => PauseToggled?.Invoke());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(L.T("tray_exit"), null, (_, _) => Exit());
        };
        // El menú se rellena al abrirse; hace falta un elemento para que Windows lo muestre la primera vez.
        _icon.ContextMenuStrip.Items.Add("…");
    }

    public static void Hide()
    {
        if (_icon is not null) _icon.Visible = false;
    }

    public static void Notify(string title, string text)
    {
        if (_icon is null || !_icon.Visible) return;
        _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.Info);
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
        Application.Current.Shutdown();
    }

    public static void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }

    // ---------- Iniciar con Windows ----------

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                string exe = Environment.ProcessPath ?? "";
                key.SetValue(RunValue, $"\"{exe}\" {TrayArgument}");
            }
            else
            {
                key.DeleteValue(RunValue, throwOnMissingValue: false);
            }
        }
    }

    /// <summary>Si la app se movió de carpeta, actualiza la ruta guardada en el inicio de Windows.</summary>
    public static void RefreshStartupPath()
    {
        try { if (StartsWithWindows) StartsWithWindows = true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }
}
