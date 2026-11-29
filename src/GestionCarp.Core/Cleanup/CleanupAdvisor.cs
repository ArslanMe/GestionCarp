using GestionCarp.Core.Common;
using GestionCarp.Core.Duplicates;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;
using GestionCarp.Core.Watch;

namespace GestionCarp.Core.Cleanup;

public enum CleanupKind
{
    Duplicates,
    Temporary,
    PartialDownloads,
    Extracted,
    Installers,
    OldLarge,
    EmptyFolders,
}

/// <summary>Algo que se podría borrar, con el motivo.</summary>
public sealed record CleanupItem(string Path, bool IsDirectory, long Size, DateTime Modified, CleanupKind Kind, string Reason, bool Recommended);

public sealed class CleanupOptions
{
    public bool FindDuplicates { get; set; } = true;

    /// <summary>«Archivos grandes olvidados»: a partir de este tamaño…</summary>
    public long LargeFileMin { get; set; } = 500L * 1024 * 1024;

    /// <summary>…y sin modificar desde hace estos días.</summary>
    public int OldDays { get; set; } = 365;

    /// <summary>Instaladores con más de estos días.</summary>
    public int InstallerDays { get; set; } = 30;

    /// <summary>Descargas a medias con más de estos días.</summary>
    public int PartialDays { get; set; } = 3;
}

/// <summary>
/// Limpieza guiada: revisa una carpeta ya analizada y propone qué se podría borrar para liberar espacio.
/// Nunca borra nada; solo sugiere (y marca como recomendado lo que es seguro).
/// </summary>
public static class CleanupAdvisor
{
    /// <summary>Basura segura: temporales y archivos que Windows/macOS crean solos.</summary>
    private static readonly string[] JunkPatterns = { "*.tmp", "*.temp", "~$*", "thumbs.db", "ehthumbs.db", ".ds_store", "._*", "*.dmp", "*.chk" };

    /// <summary>Copias de seguridad viejas: se proponen, pero sin marcar.</summary>
    private static readonly string[] BackupPatterns = { "*.bak", "*.old", "*.orig", "*~" };

    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".iso" };
    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz" };

    public static List<CleanupItem> Analyze(TreeNode root, CleanupOptions options, DateTime now,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var items = new List<CleanupItem>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var junk = JunkPatterns.Select(p => new WildcardPattern(p)).ToList();
        var backups = BackupPatterns.Select(p => new WildcardPattern(p)).ToList();
        var culture = Loc.Current.Culture;

        void Add(TreeNode node, CleanupKind kind, string reason, bool recommended)
        {
            if (!claimed.Add(node.FullPath)) return;
            items.Add(new CleanupItem(node.FullPath, node.IsDirectory, node.Size, node.LastModified, kind, reason, recommended));
        }

        // 1. Recorrido del árbol: temporales, descargas a medias, instaladores, comprimidos, grandes y vacías.
        void Walk(TreeNode folder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var names = new HashSet<string>(folder.Children.Where(c => c.IsDirectory).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            bool looksLikeProgram = folder.Children.Any(c => !c.IsDirectory && c.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

            foreach (var node in folder.Children)
            {
                if (node.IsDirectory)
                {
                    if (IsEmpty(node)) Add(node, CleanupKind.EmptyFolders, L.T("clean_r_empty"), true);
                    else Walk(node);
                    continue;
                }

                string name = node.Name;
                string ext = Path.GetExtension(name);
                double days = (now - node.LastModified).TotalDays;

                if (junk.Any(p => p.IsMatch(name)))
                    Add(node, CleanupKind.Temporary, L.T("clean_r_temp"), true);
                else if (backups.Any(p => p.IsMatch(name)))
                    Add(node, CleanupKind.Temporary, L.T("clean_r_backup"), false);
                else if (WatchFiles.IsTemporary(name) && days >= options.PartialDays)
                    Add(node, CleanupKind.PartialDownloads, L.F("clean_r_partial", (int)days), true);
                else if (ArchiveExtensions.Contains(ext) && names.Contains(ArchiveStem(name)))
                {
                    var extracted = folder.Children.First(c => c.IsDirectory && c.Name.Equals(ArchiveStem(name), StringComparison.OrdinalIgnoreCase));
                    // Solo si la carpeta parece completa (al menos tan grande como el comprimido, que suele ocupar menos).
                    if (extracted.Size >= node.Size)
                        Add(node, CleanupKind.Extracted, L.F("clean_r_extracted", extracted.Name), true);
                }
                else if (InstallerExtensions.Contains(ext) && !looksLikeProgram && days >= options.InstallerDays)
                    Add(node, CleanupKind.Installers, L.F("clean_r_installer", node.LastModified.ToString("d", culture)), false);

                if (node.Size >= options.LargeFileMin && days >= options.OldDays)
                    Add(node, CleanupKind.OldLarge, L.F("clean_r_old", node.LastModified.ToString("d", culture)), false);
            }
        }
        progress?.Report(L.T("clean_p_review"));
        Walk(root);

        // 2. Duplicados (por contenido): se conserva la copia más antigua (o la de ruta más corta).
        if (options.FindDuplicates)
        {
            var dupProgress = progress is null ? null : new Progress<DuplicateProgress>(p => progress.Report(L.F("clean_p_dups", p.Done, p.Total)));
            var groups = DuplicateFinder.Find(new[] { root.FullPath }, new DuplicateOptions { MinSize = 1024, IncludeHidden = true }, dupProgress, cancellationToken);
            foreach (var group in groups)
            {
                var keep = PickKeeper(group.Files);
                foreach (var file in group.Files.Where(f => !ReferenceEquals(f, keep)))
                {
                    if (!claimed.Add(file.Path)) continue;
                    string reason = L.F("clean_r_duplicate", Path.GetFileName(keep.Path), RelativeFolder(root.FullPath, keep.Path));
                    items.Add(new CleanupItem(file.Path, false, file.Size, file.LastModified, CleanupKind.Duplicates, reason, true));
                }
            }
        }

        return items.OrderBy(i => i.Kind).ThenByDescending(i => i.Size).ToList();
    }

    /// <summary>Qué copia se queda: la más antigua; si empatan, la de ruta más corta (la «original»).</summary>
    public static DuplicateFile PickKeeper(IReadOnlyList<DuplicateFile> files)
        => files.OrderBy(f => LooksLikeCopy(f.Path) ? 1 : 0)
                .ThenBy(f => f.LastModified)
                .ThenBy(f => f.Path.Length)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .First();

    /// <summary>«foto (2).jpg», «foto - copia.jpg», «foto - Copy.jpg», «Copia de foto.jpg»…</summary>
    public static bool LooksLikeCopy(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return System.Text.RegularExpressions.Regex.IsMatch(stem,
            @"(\(\d{1,2}\)$)|(\s-\s(copia|copy|cópia)(\s\(\d+\))?$)|(^(copia de|copy of|cópia de)\s)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>Una carpeta sin ningún archivo dentro (aunque tenga subcarpetas vacías), leída entera y sin errores.</summary>
    private static bool IsEmpty(TreeNode folder)
        => folder.FileCount == 0 && folder.Size == 0 && folder.Error is null && !folder.IsTruncated
           && folder.Children.All(c => c.IsDirectory && IsEmpty(c));

    /// <summary>«serie.tar.gz» → «serie»; «fotos.zip» → «fotos».</summary>
    private static string ArchiveStem(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
    }

    private static string RelativeFolder(string root, string path)
    {
        string folder = Path.GetRelativePath(root, Path.GetDirectoryName(path) ?? root);
        return folder == "." ? "" : folder;
    }

    /// <summary>Total por categoría: (archivos, bytes, recomendados).</summary>
    public static Dictionary<CleanupKind, (int Count, long Bytes)> Totals(IEnumerable<CleanupItem> items)
        => items.GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => (g.Count(), g.Sum(i => i.Size)));
}
