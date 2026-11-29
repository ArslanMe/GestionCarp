using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tree;

namespace GestionCarp.App.ViewModels;

/// <summary>Opciones de visualización del árbol, compartidas por todos los nodos.</summary>
public sealed class TreeDisplay
{
    public TreeDisplay(Action<TreeNodeViewModel> onSelected) => OnSelected = onSelected;

    public Action<TreeNodeViewModel> OnSelected { get; }
    public long MinSize { get; set; }
    public bool SortBySize { get; set; }

    /// <summary>Filtro de búsqueda activo: solo se muestran estos nodos (null = todos).</summary>
    public HashSet<TreeNode>? Visible { get; set; }

    /// <summary>Carpetas abiertas, para conservarlas al cambiar el orden o el filtro.</summary>
    public HashSet<string> Expanded { get; } = new(StringComparer.OrdinalIgnoreCase);

    public TreeExportOptions Options => new() { IncludeFiles = true, MinSize = MinSize, SortBySize = SortBySize };
}

/// <summary>Nodo del TreeView. Los hijos se crean solo al mostrarse, para soportar árboles enormes.</summary>
public sealed class TreeNodeViewModel : ObservableObject
{
    private readonly TreeDisplay _display;
    private readonly long _parentSize;
    private IReadOnlyList<TreeNodeViewModel>? _children;
    private bool _isSelected;

    public TreeNodeViewModel(TreeNode node, TreeDisplay display, long parentSize)
    {
        Node = node;
        _display = display;
        _parentSize = parentSize;
    }

    public TreeNode Node { get; }

    public string Name => Node.Name;

    public string Icon
    {
        get
        {
            if (Node.IsDirectory) return IsExpanded ? "📂" : "📁";
            return MediaFiles.Categorize(Node.Name) switch
            {
                FileCategory.Video => "🎬",
                FileCategory.Audio => "🎵",
                FileCategory.Image => "🖼",
                FileCategory.Subtitle => "💬",
                FileCategory.Archive => "📦",
                FileCategory.Program => "⚙",
                _ => "📄",
            };
        }
    }

    /// <summary>Fracción (0–1) que ocupa dentro de su carpeta.</summary>
    public double Fraction => _parentSize <= 0 ? 1 : Math.Clamp((double)Node.Size / _parentSize, 0, 1);

    public string PercentText
    {
        get
        {
            double percent = Fraction * 100;
            string number = percent is > 0 and < 10 ? percent.ToString("0.0", CultureInfo.CurrentCulture) : percent.ToString("0", CultureInfo.CurrentCulture);
            return number + " %";
        }
    }

    public string Details
    {
        get
        {
            if (!Node.IsDirectory) return SizeFormatter.Format(Node.Size);
            if (Node.Error is not null) return Node.Error;
            string text = L.F("node_files", SizeFormatter.Format(Node.Size), Node.FileCount);
            if (Node.FolderCount > 0) text += L.F("node_folders", Node.FolderCount);
            if (Node.IsTruncated) text += L.T("node_truncated");
            return text;
        }
    }

    /// <summary>Colores de sus etiquetas.</summary>
    public IReadOnlyList<System.Windows.Media.Brush> TagBrushes => GestionCarp.App.Services.TagService.BrushesFor(Node.FullPath);

    /// <summary>Repinta las etiquetas (de este nodo y de los hijos ya creados).</summary>
    public void RefreshTags()
    {
        OnPropertyChanged(nameof(TagBrushes));
        if (_children is null) return;
        foreach (var child in _children) child.RefreshTags();
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(PercentText));
        if (_children is null) return;
        foreach (var child in _children) child.RefreshTexts();
    }

    public IReadOnlyList<TreeNodeViewModel> Children
        => _children ??= TreeExporter.VisibleChildren(Node, _display.Options)
            .Where(c => _display.Visible is null || _display.Visible.Contains(c))
            .Select(c => new TreeNodeViewModel(c, _display, Node.Size))
            .ToList();

    public bool IsExpanded
    {
        get => _display.Expanded.Contains(Node.FullPath);
        set
        {
            if (value == IsExpanded) return;
            if (value) _display.Expanded.Add(Node.FullPath);
            else _display.Expanded.Remove(Node.FullPath);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Icon));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
                _display.OnSelected(this);
        }
    }
}
