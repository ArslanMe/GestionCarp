namespace GestionCarp.Core.Watch;

/// <summary>Un archivo que lleva mucho tiempo sin usarse en una carpeta vigilada.</summary>
public sealed record StaleFile(string Path, long Size, int Days, bool IsPartialDownload);

/// <summary>
/// Limpieza programada de una carpeta vigilada: lo que lleva N días sin tocarse (y las descargas que se
/// quedaron a medias) se avisa o se manda a la Papelera.
/// </summary>
public static class WatchCleanup
{
    /// <summary>Las descargas a medias se consideran abandonadas a los 3 días.</summary>
    public const int PartialDays = 3;

    /// <summary>¿Toca revisar ya? (una vez al día como mucho).</summary>
    public static bool IsDue(WatchRule rule, DateTime now)
        => rule.Enabled && rule.CleanupEnabled && rule.CleanupDays > 0
           && (rule.LastCleanup is not { } last || now - last >= TimeSpan.FromHours(23));

    public static List<StaleFile> FindStale(WatchRule rule, DateTime now)
    {
        var list = new List<StaleFile>();
        if (!Directory.Exists(rule.Folder) || rule.CleanupDays <= 0) return list;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(rule.Folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = rule.IncludeSubfolders,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return list;
        }

        var patterns = Common.WildcardPattern.ParseList(rule.Patterns);
        foreach (var path in files)
        {
            string name = System.IO.Path.GetFileName(path);
            if (name.StartsWith('.') || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            FileInfo info;
            try { info = new FileInfo(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!info.Exists) continue;

            // «Sin usarse» = ni creado (descargado) ni modificado desde hace N días.
            var last = info.LastWriteTime > info.CreationTime ? info.LastWriteTime : info.CreationTime;
            int days = (int)(now - last).TotalDays;
            if (WatchFiles.IsTemporary(path))
            {
                if (days >= PartialDays) list.Add(new StaleFile(path, info.Length, days, true));
                continue;
            }
            if (patterns.Count > 0 && !patterns.Any(p => p.IsMatch(name))) continue;
            if (days >= rule.CleanupDays) list.Add(new StaleFile(path, info.Length, days, false));
        }
        return list.OrderByDescending(f => f.Size).ToList();
    }
}
