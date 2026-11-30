using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using GestionCarp.Core.Rename;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>Lo que comparten las pestañas: el historial para deshacer (Ctrl+Z) y la carpeta de presets.</summary>
public static class AppServices
{
    public static string PresetsPath { get; } = Path.Combine(DesktopSettings.Folder, "presets.json");

    public static UndoHistory History { get; } = new(Path.Combine(DesktopSettings.Folder, "historial.json"));

    /// <summary>Se lanza tras renombrar, organizar, copiar o deshacer (las pestañas refrescan sus listas).</summary>
    public static event Action? FilesChanged;

    public static void Record(RenameResult result)
    {
        if (!result.Success || result.Batch is null) return;
        History.Push(result.Batch);
        foreach (var op in result.Executed) Tags.Store.Move(op.SourcePath, op.TargetPath);
        FilesChanged?.Invoke();
    }

    public static RenameResult Undo()
    {
        var result = History.UndoLast();
        if (result.Success)
        {
            foreach (var op in result.Executed) Tags.Store.Move(op.SourcePath, op.TargetPath);
            FilesChanged?.Invoke();
        }
        return result;
    }
}

/// <summary>
/// Papelera: en Linux usa «gio trash» (lo mismo que Nautilus, Nemo o Caja) o, si no está, la papelera estándar de
/// freedesktop en ~/.local/share/Trash; en Windows, la Papelera de reciclaje. Lo que se borra se puede recuperar.
/// </summary>
public static class TrashService
{
    /// <summary>Devuelve los elementos que ya no están en su sitio.</summary>
    public static List<string> Send(IReadOnlyCollection<string> paths)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        foreach (var path in existing)
        {
            try
            {
                if (OperatingSystem.IsWindows()) SendWindows(path);
                else if (!TryGio(path)) SendFreedesktop(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return existing.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
    }

    private static void SendWindows(string path)
    {
        if (Directory.Exists(path))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    private static bool? _hasGio;

    private static bool TryGio(string path)
    {
        if (_hasGio == false) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("gio", new[] { "trash", "--", path }) { RedirectStandardError = true, UseShellExecute = false });
            if (process is null) return false;
            process.WaitForExit(30_000);
            _hasGio = true;
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            _hasGio = false; // no hay gio en este sistema
            return false;
        }
    }

    /// <summary>Especificación freedesktop.org: el archivo va a Trash/files y su ruta original a Trash/info.</summary>
    private static void SendFreedesktop(string path)
    {
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        string files = Path.Combine(dataHome, "Trash", "files"), info = Path.Combine(dataHome, "Trash", "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string target = name;
        for (int n = 2; File.Exists(Path.Combine(files, target)) || Directory.Exists(Path.Combine(files, target)) || File.Exists(Path.Combine(info, target + ".trashinfo")); n++)
            target = $"{Path.GetFileNameWithoutExtension(name)}.{n}{Path.GetExtension(name)}";
        File.WriteAllText(Path.Combine(info, target + ".trashinfo"),
            $"[Trash Info]\nPath={Uri.EscapeDataString(Path.GetFullPath(path)).Replace("%2F", "/")}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
        if (Directory.Exists(path)) Directory.Move(path, Path.Combine(files, target));
        else File.Move(path, Path.Combine(files, target));
    }
}
