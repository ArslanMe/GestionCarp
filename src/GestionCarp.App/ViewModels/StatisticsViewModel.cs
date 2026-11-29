using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;

namespace GestionCarp.App.ViewModels;

/// <summary>Una fila del gráfico de barras de estadísticas.</summary>
public sealed record StatRow(string Icon, string Label, string SizeText, string Info, double Fraction, Brush Color, string? Path = null);

/// <summary>Estadísticas de la carpeta exportada: espacio por tipo y archivos más grandes.</summary>
public static class StatisticsBuilder
{
    private static readonly Dictionary<FileCategory, (string Icon, string Key, string Color)> Looks = new()
    {
        [FileCategory.Video] = ("🎬", "cat_video", "#2563EB"),
        [FileCategory.Audio] = ("🎵", "cat_audio", "#7C3AED"),
        [FileCategory.Image] = ("🖼", "cat_image", "#059669"),
        [FileCategory.Subtitle] = ("💬", "cat_subtitle", "#0891B2"),
        [FileCategory.Document] = ("📄", "cat_document", "#D97706"),
        [FileCategory.Archive] = ("📦", "cat_archive", "#DC2626"),
        [FileCategory.Program] = ("⚙", "cat_program", "#475569"),
        [FileCategory.Other] = ("📎", "cat_other", "#94A3B8"),
    };

    private static Brush BrushFrom(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>Color de cada tipo de archivo (el mismo en estadísticas y en el mapa de bloques).</summary>
    public static Color CategoryColor(FileCategory category)
        => (Color)ColorConverter.ConvertFromString(Looks[category].Color);

    public static (List<StatRow> Categories, List<StatRow> Largest, string Summary) Build(TreeNode root)
    {
        var stats = TreeStatistics.Compute(root, top: 25);
        var categories = stats.Categories.Select(c =>
        {
            var look = Looks[c.Category];
            double fraction = stats.TotalSize > 0 ? (double)c.Size / stats.TotalSize : 0;
            return new StatRow(look.Icon, L.T(look.Key), SizeFormatter.Format(c.Size),
                L.F("stats_files_pct", c.Count, fraction * 100), fraction, BrushFrom(look.Color));
        }).ToList();

        long biggest = stats.LargestFiles.Count > 0 ? stats.LargestFiles[0].Size : 0;
        var largest = stats.LargestFiles.Select(f =>
        {
            var look = Looks[MediaFiles.Categorize(f.Name)];
            string folder = Path.GetRelativePath(root.FullPath, Path.GetDirectoryName(f.FullPath) ?? root.FullPath);
            return new StatRow(look.Icon, f.Name, SizeFormatter.Format(f.Size), folder == "." ? "" : folder,
                biggest > 0 ? (double)f.Size / biggest : 0, BrushFrom(look.Color), f.FullPath);
        }).ToList();

        string summary = L.F("stats_summary", stats.TotalFiles, SizeFormatter.Format(stats.TotalSize));
        return (categories, largest, summary);
    }
}
