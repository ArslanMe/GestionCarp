using GestionCarp.Core.Common;

namespace GestionCarp.Core.Tree;

public sealed record CategoryStat(FileCategory Category, long Size, int Count);

/// <summary>Resumen de una carpeta analizada: espacio por tipo de archivo y los archivos más grandes.</summary>
public sealed class TreeStatistics
{
    public required IReadOnlyList<CategoryStat> Categories { get; init; }
    public required IReadOnlyList<TreeNode> LargestFiles { get; init; }
    public long TotalSize { get; init; }
    public int TotalFiles { get; init; }

    public static TreeStatistics Compute(TreeNode root, int top = 20)
    {
        var sizes = new Dictionary<FileCategory, (long Size, int Count)>();
        var largest = new PriorityQueue<TreeNode, long>();
        long total = 0;
        int files = 0;

        var stack = new Stack<TreeNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var child in node.Children)
            {
                if (child.IsDirectory)
                {
                    stack.Push(child);
                    continue;
                }
                var category = MediaFiles.Categorize(child.Name);
                var current = sizes.GetValueOrDefault(category);
                sizes[category] = (current.Size + child.Size, current.Count + 1);
                total += child.Size;
                files++;

                largest.Enqueue(child, child.Size);
                if (largest.Count > top) largest.Dequeue();
            }
        }

        var biggest = new List<TreeNode>();
        while (largest.Count > 0) biggest.Add(largest.Dequeue());
        biggest.Reverse();

        return new TreeStatistics
        {
            Categories = sizes.Select(kv => new CategoryStat(kv.Key, kv.Value.Size, kv.Value.Count))
                .OrderByDescending(c => c.Size).ToList(),
            LargestFiles = biggest,
            TotalSize = total,
            TotalFiles = files,
        };
    }
}
