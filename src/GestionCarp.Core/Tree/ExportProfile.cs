namespace GestionCarp.Core.Tree;

/// <summary>Una combinación de opciones de exportación guardada con un nombre.</summary>
public sealed class ExportProfile
{
    public string Name { get; set; } = "";
    public TreeExportFormat Format { get; set; } = TreeExportFormat.Text;
    public bool IncludeFiles { get; set; } = true;
    public bool ShowSizes { get; set; }
    public bool ShowDates { get; set; }
    public bool ShowCounts { get; set; }
    public int MaxDepth { get; set; }

    /// <summary>¿Coinciden las opciones (sin mirar el nombre)?</summary>
    public bool SameOptions(ExportProfile other)
        => Format == other.Format && IncludeFiles == other.IncludeFiles && ShowSizes == other.ShowSizes
           && ShowDates == other.ShowDates && ShowCounts == other.ShowCounts && MaxDepth == other.MaxDepth;
}

public static class ExportProfiles
{
    /// <summary>Guarda (o sustituye por nombre) un perfil. Devuelve la lista nueva.</summary>
    public static List<ExportProfile> Save(IEnumerable<ExportProfile>? profiles, ExportProfile profile)
    {
        var list = (profiles ?? Enumerable.Empty<ExportProfile>()).ToList();
        int index = list.FindIndex(p => string.Equals(p.Name, profile.Name, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0) list[index] = profile; else list.Add(profile);
        return list;
    }

    /// <summary>Perfiles de ejemplo para los usos más habituales.</summary>
    public static List<ExportProfile> Defaults(Func<string, string> text) => new()
    {
        new ExportProfile { Name = text("prof_chat"), Format = TreeExportFormat.Text, IncludeFiles = false, MaxDepth = 3 },
        new ExportProfile { Name = text("prof_inventory"), Format = TreeExportFormat.Excel, IncludeFiles = true, ShowSizes = true, ShowDates = true },
        new ExportProfile { Name = text("prof_report"), Format = TreeExportFormat.Word, IncludeFiles = false, ShowSizes = true, ShowCounts = true, MaxDepth = 2 },
        new ExportProfile { Name = text("prof_markdown"), Format = TreeExportFormat.Markdown, IncludeFiles = true },
        new ExportProfile { Name = text("prof_web"), Format = TreeExportFormat.Html, IncludeFiles = true, ShowSizes = true, ShowCounts = true },
    };
}
