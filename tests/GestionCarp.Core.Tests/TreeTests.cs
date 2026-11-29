using GestionCarp.Core.Tree;

namespace GestionCarp.Core.Tests;

public class TreeTests
{
    [Fact]
    public void ScansAndExportsTextTree()
    {
        using var t = new TempFolder();
        t.File("Temporada 1/Cap10.mkv", "1234");
        t.File("Temporada 1/Cap2.mkv", "12");
        t.File("Temporada 2/Cap1.mkv");
        t.File("notas.txt");

        var root = TreeScanner.Scan(t.Path, new TreeScanOptions());
        Assert.Equal(4, root.FileCount);
        Assert.Equal(2, root.FolderCount);
        Assert.Equal(8, root.Size);

        string text = TreeExporter.Export(root, new TreeExportOptions());
        var lines = text.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(new[]
        {
            Path.GetFileName(t.Path) + "/",
            "├── Temporada 1/",
            "│   ├── Cap2.mkv",
            "│   └── Cap10.mkv",
            "├── Temporada 2/",
            "│   └── Cap1.mkv",
            "└── notas.txt",
        }, lines);
    }

    [Fact]
    public void RespectsFiltersDepthAndFoldersOnly()
    {
        using var t = new TempFolder();
        t.File("a/b/c/deep.mkv");
        t.File("a/x.mkv");
        t.File("a/x.txt");
        t.File("node_modules/lib.js");

        var root = TreeScanner.Scan(t.Path, new TreeScanOptions
        {
            MaxDepth = 2,
            ExcludePatterns = { "node_modules" },
            FilePatterns = { "*.mkv" },
        });

        Assert.Single(root.Children); // solo "a"
        var a = root.Children[0];
        Assert.Equal(new[] { "b", "x.mkv" }, a.Children.Select(c => c.Name));
        Assert.True(a.Children[0].IsTruncated);

        string foldersOnly = TreeExporter.Export(root, new TreeExportOptions { IncludeFiles = false });
        Assert.DoesNotContain("x.mkv", foldersOnly);
        Assert.Contains("└── …", foldersOnly);
    }

    [Fact]
    public void ExportsMarkdownAndJson()
    {
        using var t = new TempFolder();
        t.File("Serie_A/ep*1.mkv".Replace("*", "_"));

        var root = TreeScanner.Scan(t.Path, new TreeScanOptions());
        string md = TreeExporter.Export(root, new TreeExportOptions { Format = TreeExportFormat.Markdown });
        Assert.Contains("  - 📁 **Serie\\_A/**", md);
        Assert.Contains("    - 📄 ep\\_1.mkv", md);

        string json = TreeExporter.Export(root, new TreeExportOptions { Format = TreeExportFormat.Json, ShowSizes = true });
        Assert.Contains("\"nombre\": \"Serie_A\"", json);
        Assert.Contains("\"bytes\": 1", json);
    }
}

public class TreeSizeTests
{
    [Fact]
    public void FiltersBySizeSortsAndComputesStatistics()
    {
        using var t = new TempFolder();
        t.File("Series/a.mkv", new string('x', 5000));
        t.File("Series/b.mkv", new string('x', 3000));
        t.File("Series/a.srt", new string('x', 10));
        t.File("Fotos/f.jpg", new string('x', 2000));
        t.File("notas.txt", new string('x', 50));

        var root = TreeScanner.Scan(t.Path, new TreeScanOptions());

        var bySize = TreeExporter.VisibleChildren(root, new TreeExportOptions { SortBySize = true });
        Assert.Equal(new[] { "Series", "Fotos", "notas.txt" }, bySize.Select(n => n.Name));

        var big = TreeExporter.VisibleChildren(root, new TreeExportOptions { MinSize = 2500 });
        Assert.Equal(new[] { "Series" }, big.Select(n => n.Name));

        string text = TreeExporter.Export(root, new TreeExportOptions { MinSize = 1000, SortBySize = true });
        Assert.Contains("a.mkv", text);
        Assert.DoesNotContain("a.srt", text);
        Assert.True(text.IndexOf("a.mkv", StringComparison.Ordinal) < text.IndexOf("b.mkv", StringComparison.Ordinal));

        var stats = Tree.TreeStatistics.Compute(root, top: 2);
        Assert.Equal(10060, stats.TotalSize);
        Assert.Equal(5, stats.TotalFiles);
        Assert.Equal(GestionCarp.Core.Common.FileCategory.Video, stats.Categories[0].Category);
        Assert.Equal((8000L, 2), (stats.Categories[0].Size, stats.Categories[0].Count));
        Assert.Equal(new[] { "a.mkv", "b.mkv" }, stats.LargestFiles.Select(n => n.Name));
    }
}
