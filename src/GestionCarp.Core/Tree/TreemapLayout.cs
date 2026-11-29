using GestionCarp.Core.Common;

namespace GestionCarp.Core.Tree;

/// <summary>Rectángulo (en píxeles) sin depender de WPF.</summary>
public readonly record struct BlockRect(double X, double Y, double Width, double Height)
{
    public double Area => Width * Height;
    public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
}

/// <summary>Un bloque del mapa: un archivo, o una carpeta demasiado pequeña para dibujar su contenido.</summary>
public sealed record TreemapBlock(TreeNode Node, BlockRect Rect, int Depth, FileCategory? Category);

/// <summary>El contorno de una carpeta del mapa (para dibujar la separación entre carpetas).</summary>
public sealed record TreemapFolder(TreeNode Node, BlockRect Rect, int Depth);

public sealed class TreemapResult
{
    public List<TreemapBlock> Blocks { get; } = new();
    public List<TreemapFolder> Folders { get; } = new();

    /// <summary>El bloque bajo un punto (el más pequeño si hay varios).</summary>
    public TreemapBlock? HitTest(double x, double y)
    {
        for (int i = Blocks.Count - 1; i >= 0; i--)
            if (Blocks[i].Rect.Contains(x, y)) return Blocks[i];
        return null;
    }

    /// <summary>Rectángulo de un nodo (archivo o carpeta), si se dibujó.</summary>
    public BlockRect? Find(TreeNode node)
    {
        foreach (var block in Blocks) if (ReferenceEquals(block.Node, node)) return block.Rect;
        foreach (var folder in Folders) if (ReferenceEquals(folder.Node, node)) return folder.Rect;
        return null;
    }
}

/// <summary>
/// Mapa de bloques (treemap) al estilo de WinDirStat: cada archivo es un rectángulo con un área proporcional
/// a su tamaño, agrupado por carpetas. Usa el algoritmo «squarified» (bloques lo más cuadrados posible).
/// </summary>
public static class TreemapLayout
{
    /// <param name="minArea">Por debajo de este área (píxeles²) una carpeta se dibuja como un solo bloque.</param>
    public static TreemapResult Layout(TreeNode root, BlockRect bounds, double minArea = 12)
    {
        var result = new TreemapResult();
        if (root.Size <= 0 || bounds.Width < 1 || bounds.Height < 1) return result;
        Place(root, bounds, 0, minArea, result);
        return result;
    }

    private static void Place(TreeNode node, BlockRect rect, int depth, double minArea, TreemapResult result)
    {
        if (!node.IsDirectory)
        {
            result.Blocks.Add(new TreemapBlock(node, rect, depth, MediaFiles.Categorize(node.Name)));
            return;
        }

        var children = node.Children.Where(c => c.Size > 0).OrderByDescending(c => c.Size).ToList();
        if (children.Count == 0 || rect.Area < minArea * 4)
        {
            // Carpeta sin contenido conocido o demasiado pequeña: un bloque gris.
            result.Blocks.Add(new TreemapBlock(node, rect, depth, null));
            return;
        }

        result.Folders.Add(new TreemapFolder(node, rect, depth));
        double total = children.Sum(c => (double)c.Size);
        double scale = rect.Area / total;
        var items = children.Select(c => (Node: c, Area: c.Size * scale)).ToList();

        foreach (var (child, childRect) in Squarify(items, rect))
        {
            bool tiny = childRect.Width < 0.5 || childRect.Height < 0.5;
            if (tiny && !child.IsDirectory) continue;   // archivos invisibles: no se dibujan
            if (child.IsDirectory && (tiny || childRect.Area < minArea))
                result.Blocks.Add(new TreemapBlock(child, childRect, depth + 1, null));
            else
                Place(child, childRect, depth + 1, minArea, result);
        }
    }

    /// <summary>Reparte los elementos (ya ordenados de mayor a menor) en filas que mantienen proporciones cuadradas.</summary>
    private static IEnumerable<(TreeNode Node, BlockRect Rect)> Squarify(List<(TreeNode Node, double Area)> items, BlockRect rect)
    {
        var placed = new List<(TreeNode, BlockRect)>(items.Count);
        int start = 0;
        var free = rect;
        while (start < items.Count && free.Width > 0 && free.Height > 0)
        {
            double side = Math.Min(free.Width, free.Height);
            int end = start + 1;
            double rowArea = items[start].Area;
            double worst = Worst(items, start, end, rowArea, side);
            while (end < items.Count)
            {
                double nextArea = rowArea + items[end].Area;
                double nextWorst = Worst(items, start, end + 1, nextArea, side);
                if (nextWorst > worst) break;
                rowArea = nextArea;
                worst = nextWorst;
                end++;
            }

            // La fila ocupa una franja a lo largo del lado corto.
            bool horizontal = free.Width >= free.Height; // franja vertical a la izquierda
            double thickness = rowArea / side;
            double offset = 0;
            for (int i = start; i < end; i++)
            {
                double length = items[i].Area / thickness;
                var r = horizontal
                    ? new BlockRect(free.X, free.Y + offset, thickness, length)
                    : new BlockRect(free.X + offset, free.Y, length, thickness);
                placed.Add((items[i].Node, r));
                offset += length;
            }
            free = horizontal
                ? new BlockRect(free.X + thickness, free.Y, Math.Max(0, free.Width - thickness), free.Height)
                : new BlockRect(free.X, free.Y + thickness, free.Width, Math.Max(0, free.Height - thickness));
            start = end;
        }
        return placed;
    }

    /// <summary>Peor relación de aspecto de una fila (cuanto más cerca de 1, más cuadrados).</summary>
    private static double Worst(List<(TreeNode Node, double Area)> items, int start, int end, double rowArea, double side)
    {
        double max = 0, min = double.MaxValue;
        for (int i = start; i < end; i++)
        {
            max = Math.Max(max, items[i].Area);
            min = Math.Min(min, items[i].Area);
        }
        double s2 = side * side, r2 = rowArea * rowArea;
        return Math.Max(s2 * max / r2, r2 / (s2 * Math.Max(min, 1e-9)));
    }
}

/// <summary>Utilidades para moverse por el árbol sin referencias al padre.</summary>
public static class TreeNodePaths
{
    /// <summary>Los nodos desde la raíz hasta el buscado (ambos incluidos), o null si no está dentro.</summary>
    public static List<TreeNode>? PathTo(TreeNode root, TreeNode target)
    {
        var path = new List<TreeNode>();
        return Walk(root) ? path : null;

        bool Walk(TreeNode node)
        {
            path.Add(node);
            if (ReferenceEquals(node, target)) return true;
            if (node.IsDirectory && IsUnder(target.FullPath, node.FullPath))
                foreach (var child in node.Children)
                    if (Walk(child)) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    private static bool IsUnder(string path, string folder)
        => path.Length > folder.Length && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
}
