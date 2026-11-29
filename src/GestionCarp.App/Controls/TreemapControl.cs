using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GestionCarp.App.ViewModels;
using GestionCarp.Core.Common;
using GestionCarp.Core.Tree;

namespace GestionCarp.App.Controls;

/// <summary>
/// Mapa de bloques: dibuja cada archivo como un rectángulo proporcional a su tamaño, coloreado por tipo y
/// agrupado por carpetas. Se dibuja directamente (sin un elemento por bloque) para aguantar miles de archivos.
/// </summary>
public sealed class TreemapControl : FrameworkElement
{
    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(TreeNode), typeof(TreemapControl), new FrameworkPropertyMetadata(null, (d, _) => ((TreemapControl)d).Relayout()));

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
        nameof(Selected), typeof(TreeNode), typeof(TreemapControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(TreemapControl), new FrameworkPropertyMetadata(Brushes.White, (d, _) => ((TreemapControl)d).Relayout()));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(TreemapControl), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Dictionary<FileCategory, Brush> CategoryBrushes = new();
    private static readonly Brush FolderBrush = Cushion(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly Brush HoverBrush = Frozen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)));

    private TreemapResult? _map;
    private DrawingGroup? _base;
    private TreemapBlock? _hover;

    public TreemapControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
    }

    /// <summary>La carpeta que se dibuja.</summary>
    public TreeNode? Root { get => (TreeNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }

    /// <summary>El nodo marcado (archivo o carpeta), normalmente lo seleccionado en el árbol.</summary>
    public TreeNode? Selected { get => (TreeNode?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>Color de las separaciones (el fondo de la tarjeta, para que cambie con el tema).</summary>
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }

    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    /// <summary>Clic en un bloque.</summary>
    public event Action<TreeNode>? BlockClicked;

    /// <summary>Doble clic en un bloque (para acercarse a su carpeta).</summary>
    public event Action<TreeNode>? BlockDoubleClicked;

    /// <summary>Clic derecho en un bloque.</summary>
    public event Action<TreeNode>? BlockRightClicked;

    /// <summary>El bloque bajo el ratón cambia (null al salir).</summary>
    public event Action<TreeNode?>? HoverChanged;

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>Un degradado suave que da sensación de relieve («cojín»), como en WinDirStat.</summary>
    private static Brush Cushion(Color color)
    {
        Color Mix(Color c, Color with, double amount) => Color.FromRgb(
            (byte)(c.R + (with.R - c.R) * amount), (byte)(c.G + (with.G - c.G) * amount), (byte)(c.B + (with.B - c.B) * amount));
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Mix(color, Colors.White, 0.35), 0),
                new GradientStop(color, 0.55),
                new GradientStop(Mix(color, Colors.Black, 0.25), 1),
            },
        };
        return Frozen(brush);
    }

    private static Brush BrushFor(FileCategory? category)
    {
        if (category is not { } c) return FolderBrush;
        if (!CategoryBrushes.TryGetValue(c, out var brush))
            CategoryBrushes[c] = brush = Cushion(StatisticsBuilder.CategoryColor(c));
        return brush;
    }

    /// <summary>Vuelve a calcular la disposición (por ejemplo, tras un nuevo análisis).</summary>
    public void Relayout()
    {
        _map = null;
        _base = null;
        SetHover(null);
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Relayout();
    }

    private void EnsureLayout()
    {
        if (_map is not null || Root is null || ActualWidth < 4 || ActualHeight < 4) return;
        _map = TreemapLayout.Layout(Root, new BlockRect(0, 0, ActualWidth, ActualHeight));

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var thin = new Pen(LineBrush, 0.6);
            thin.Freeze();
            foreach (var block in _map.Blocks)
                dc.DrawRectangle(BrushFor(block.Category), thin, ToRect(block.Rect));

            // Separación más marcada entre las carpetas de primer y segundo nivel.
            foreach (var folder in _map.Folders)
            {
                if (folder.Depth is < 1 or > 2) continue;
                var pen = new Pen(LineBrush, folder.Depth == 1 ? 2.2 : 1.2);
                pen.Freeze();
                dc.DrawRectangle(null, pen, ToRect(folder.Rect));
            }
        }
        group.Freeze();
        _base = group;
    }

    private static Rect ToRect(BlockRect r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // para recibir el ratón en todo el área
        EnsureLayout();
        if (_map is null || _base is null) return;
        dc.DrawDrawing(_base);

        if (_hover is not null) dc.DrawRectangle(HoverBrush, null, ToRect(_hover.Rect));

        if (Selected is not null && _map.Find(Selected) is { } selected)
        {
            var rect = ToRect(selected);
            rect.Inflate(-1, -1);
            if (rect.Width < 2 || rect.Height < 2) rect = ToRect(selected);
            dc.DrawRectangle(null, new Pen(Brushes.Black, 3.5), rect);
            dc.DrawRectangle(null, new Pen(Brushes.White, 2), rect);
        }
    }

    private void SetHover(TreemapBlock? block)
    {
        if (ReferenceEquals(block, _hover)) return;
        _hover = block;
        HoverChanged?.Invoke(block?.Node);
        InvalidateVisual();
    }

    private TreemapBlock? BlockAt(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        return _map?.HitTest(p.X, p.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(BlockAt(e));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (BlockAt(e) is not { } block) return;
        if (e.ClickCount >= 2) BlockDoubleClicked?.Invoke(block.Node);
        else BlockClicked?.Invoke(block.Node);
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (BlockAt(e) is not { } block) return;
        BlockRightClicked?.Invoke(block.Node);
        e.Handled = true;
    }
}
