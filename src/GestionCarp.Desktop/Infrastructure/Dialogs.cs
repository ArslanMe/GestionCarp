using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using GestionCarp.Core.Localization;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>Mensajes, preguntas y elegir carpetas o archivos (con los diálogos del sistema).</summary>
public static class Dialogs
{
    public static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static Task InfoAsync(string message) => ShowAsync(message, false);
    public static Task ErrorAsync(string message) => ShowAsync(message, false, error: true);
    public static Task<bool> ConfirmAsync(string message) => ShowAsync(message, true);

    private static async Task<bool> ShowAsync(string message, bool ask, bool error = false)
    {
        if (Owner is not { } owner) return false;
        bool result = false;
        var window = new Window
        {
            Title = "GestionCarp",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            MaxWidth = 520,
        };
        var ok = new Button { Content = ask ? L.T("dlg_yes") : L.T("dlg_ok"), IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("primary");
        ok.Click += (_, _) => { result = true; window.Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        if (ask)
        {
            var no = new Button { Content = L.T("dlg_no"), IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            no.Click += (_, _) => window.Close();
            buttons.Children.Add(no);
        }
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        if (error) text.Foreground = Brushes.IndianRed;
        window.Content = new StackPanel { Margin = new Thickness(20), Children = { text, buttons } };
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Pide un texto. Devuelve null si se cancela.</summary>
    public static async Task<string?> PromptAsync(string title, string message, string initial = "")
    {
        if (Owner is not { } owner) return null;
        string? result = null;
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var box = new TextBox { Text = initial, MinWidth = 360, Margin = new Thickness(0, 8, 0, 14) };
        var ok = new Button { Content = L.T("dlg_ok"), IsDefault = true, MinWidth = 90 };
        ok.Classes.Add("primary");
        ok.Click += (_, _) => { result = box.Text; window.Close(); };
        var cancel = new Button { Content = L.T("btn_cancel"), IsCancel = true, MinWidth = 90 };
        cancel.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                box,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { ok, cancel } },
            },
        };
        window.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PickFolderAsync(string title)
    {
        if (Owner?.StorageProvider is not { } storage) return null;
        var result = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string[]> PickFilesAsync(string title)
    {
        if (Owner?.StorageProvider is not { } storage) return System.Array.Empty<string>();
        var result = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true });
        return result.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Select(p => p!).ToArray();
    }

    public static async Task<string?> SaveFileAsync(string title, string suggestedName, string extension)
    {
        if (Owner?.StorageProvider is not { } storage) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
        });
        return file?.TryGetLocalPath();
    }

    public static async Task CopyTextAsync(string text)
    {
        if (Owner?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }
}
