using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>Comando sencillo para enlazar botones.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
        All.Add(new WeakReference<RelayCommand>(this));
    }

    private static readonly List<WeakReference<RelayCommand>> All = new();

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) _execute(parameter); }
    public void Raise() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Vuelve a evaluar si se pueden usar todos los botones (como CommandManager en WPF).</summary>
    public static void RefreshAll()
    {
        All.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var weak in All.ToArray())
            if (weak.TryGetTarget(out var command)) command.Raise();
    }
}

/// <summary>Opción de un desplegable cuyo texto cambia con el idioma.</summary>
public sealed class Choice : ObservableObject
{
    private readonly string _key;

    public Choice(object value, string key)
    {
        Value = value;
        _key = key;
        Loc.Current.LanguageChanged += (_, _) => OnPropertyChanged(nameof(Label));
    }

    public object Value { get; }
    public string Label => L.T(_key);
    public override string ToString() => Label;
}

/// <summary>
/// Fuente de los textos traducidos: «{l:Tr …}» en XAML se enlaza a Tr.Instance[clave] y se actualiza solo
/// al cambiar de idioma.
/// </summary>
public sealed class TrSource : INotifyPropertyChanged
{
    public static TrSource Instance { get; } = new();

    private TrSource() => Loc.Current.LanguageChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    /// <summary>
    /// Sin el selector de variante U+FE0F («✏️» → «✏»): algunas fuentes de Linux lo miden mal y cortan el texto que sigue.
    /// </summary>
    public string this[string key] => L.T(key).Replace("\uFE0F", "");

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Texto traducido en XAML: Text="{l:Tr btn_browse}".</summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }
    public TrExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    /// <summary>"Icon" = solo el emoji del principio; "Text" = el resto. Vacío = todo.</summary>
    public string Part { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = TrSource.Instance, Mode = BindingMode.OneWay };
        if (Part.Length > 0) binding.Converter = new Avalonia.Data.Converters.FuncValueConverter<string?, string>(text => Split(text ?? "", Part));
        return binding;
    }

    /// <summary>«📁  Explorador» → icono «📁» y texto «Explorador» (se dibujan por separado: Linux mide mal el emoji junto al texto).</summary>
    public static string Split(string text, string part)
    {
        int space = text.IndexOf(' ');
        bool hasIcon = space > 0 && !char.IsLetterOrDigit(text[0]);
        if (!hasIcon) return part == "Icon" ? "" : text;
        return part == "Icon" ? text[..space] : text[(space + 1)..].Trim();
    }
}

/// <summary>Ajustes de la versión multiplataforma (en ~/.local/share/GestionCarp en Linux).</summary>
public sealed class DesktopSettings
{
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp");
    private static string FilePath => Path.Combine(Folder, "ajustes-escritorio.json");

    public string Language { get; set; } = "";
    public string Theme { get; set; } = "system";
    public List<string> RecentFolders { get; set; } = new();
    public List<string>? SearchHistory { get; set; }
    public List<FavoriteSearch>? SearchFavorites { get; set; }
    public List<GestionCarp.Core.Backup.BackupJob> BackupJobs { get; set; } = new();
    public List<GestionCarp.Core.Watch.WatchRule> WatchRules { get; set; } = new();
    /// <summary>Al cerrar la ventana con vigilancia o copias automáticas, seguir en la bandeja.</summary>
    public bool KeepInTray { get; set; } = true;
    /// <summary>Avisos del escritorio cuando se procesan archivos con la ventana oculta.</summary>
    public bool Notify { get; set; } = true;
    /// <summary>Carpeta de mi-antivirus (vacío = buscarlo en los sitios habituales).</summary>
    public string AntivirusFolder { get; set; } = "";
    public bool SearchContent { get; set; } = true;
    public bool SearchOcr { get; set; }
    public bool ShowPreview { get; set; } = true;
    public bool AutoSnapshots { get; set; } = true;
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }
    public double SearchPreviewWidth { get; set; } = 340;

    public static DesktopSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(FilePath)) ?? new DesktopSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new DesktopSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void RememberFolder(string path)
    {
        RecentFolders.RemoveAll(p => string.Equals(p, path, StringComparison.Ordinal));
        RecentFolders.Insert(0, path);
        if (RecentFolders.Count > 8) RecentFolders.RemoveRange(8, RecentFolders.Count - 8);
        Save();
    }
}

/// <summary>Abrir archivos y carpetas con el programa del sistema (xdg-open en Linux, Explorador en Windows, open en macOS).</summary>
public static class Platform
{
    public static void Open(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { path });
            else Process.Start("xdg-open", new[] { path });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _ = Dialogs.ErrorAsync(ex.Message);
        }
    }

    /// <summary>Muestra el archivo en su carpeta (en Linux se abre la carpeta: no todos los gestores saben marcarlo).</summary>
    public static void ShowInFolder(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { _ = Dialogs.ErrorAsync(ex.Message); }
            return;
        }
        Open(Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
    }
}
