using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GestionCarp.Core.Common;
using GestionCarp.Core.Tree;

namespace GestionCarp.Desktop.Controls;

/// <summary>Mapa de bloques: cada archivo es un rectángulo del tamaño que ocupa, coloreado por tipo y agrupado por carpetas.</summary>
public sealed class TreemapControl : Control
{
    public static readonly StyledProperty<TreeNode?> RootProperty = AvaloniaProperty.Register<TreemapControl, TreeNode?>(nameof(Root));
    public static readonly StyledProperty<TreeNode?> SelectedProperty = AvaloniaProperty.Register<TreemapControl, TreeNode?>(nameof(Selected));

    /// <summary>Los mismos colores que las estadísticas.</summary>
    public static readonly IReadOnlyDictionary<FileCategory, Color> Colors = new Dictionary<FileCategory, Color>
    {
        [FileCategory.Video] = Color.Parse("#2563EB"),
        [FileCategory.Audio] = Color.Parse("#7C3AED"),
        [FileCategory.Image] = Color.Parse("#059669"),
        [FileCategory.Subtitle] = Color.Parse("#0891B2"),
        [FileCategory.Document] = Color.Parse("#D97706"),
        [FileCategory.Archive] = Color.Parse("#DC2626"),
        [FileCategory.Program] = Color.Parse("#475569"),
        [FileCategory.Other] = Color.Parse("#94A3B8"),
    };

    private static readonly Dictionary<FileCategory, IBrush> Brushes = new();
    private static readonly IBrush FolderBrush = Cushion(Color.Parse("#9CA3AF"));
    private TreemapResult? _map;
    private TreemapBlock? _hover;

    static TreemapControl()
    {
        AffectsRender<TreemapControl>(SelectedProperty);
        RootProperty.Changed.AddClassHandler<TreemapControl>((c, _) => c.Relayout());
    }

    public TreemapControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public TreeNode? Root { get => GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public TreeNode? Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    public event Action<TreeNode>? BlockClicked;
    public event Action<TreeNode>? BlockDoubleClicked;
    public event Action<TreeNode?>? HoverChanged;

    private static IBrush Cushion(Color c)
    {
        Color Mix(Color with, double t) => Color.FromRgb((byte)(c.R + (with.R - c.R) * t), (byte)(c.G + (with.G - c.G) * t), (byte)(c.B + (with.B - c.B) * t));
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Mix(Avalonia.Media.Colors.White, 0.35), 0), new GradientStop(c, 0.55), new GradientStop(Mix(Avalonia.Media.Colors.Black, 0.25), 1) },
        }.ToImmutable();
    }

    private static IBrush BrushFor(FileCategory? category)
    {
        if (category is not { } c) return FolderBrush;
        if (!Brushes.TryGetValue(c, out var b)) Brushes[c] = b = Cushion(Colors[c]);
        return b;
    }

    private void Relayout()
    {
        _map = null;
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Relayout();
    }

    private static Rect R(BlockRect r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Avalonia.Media.Brushes.Transparent, new Rect(Bounds.Size));
        if (Root is null || Bounds.Width < 4 || Bounds.Height < 4) return;
        _map ??= TreemapLayout.Layout(Root, new BlockRect(0, 0, Bounds.Width, Bounds.Height));
        var line = new Pen(this.FindResource("CardBrush") as IBrush ?? Avalonia.Media.Brushes.White, 0.6);
        foreach (var block in _map.Blocks) context.DrawRectangle(BrushFor(block.Category), line, R(block.Rect));
        foreach (var folder in _map.Folders)
            if (folder.Depth is 1 or 2) context.DrawRectangle(null, new Pen(line.Brush, folder.Depth == 1 ? 2.2 : 1.2), R(folder.Rect));
        if (_hover is not null) context.FillRectangle(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), R(_hover.Rect));
        if (Selected is not null && _map.Find(Selected) is { } sel)
        {
            var rect = R(sel).Deflate(1);
            context.DrawRectangle(null, new Pen(Avalonia.Media.Brushes.Black, 3.5), rect);
            context.DrawRectangle(null, new Pen(Avalonia.Media.Brushes.White, 2), rect);
        }
    }

    private TreemapBlock? At(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        return _map?.HitTest(p.X, p.Y);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var block = At(e);
        if (ReferenceEquals(block, _hover)) return;
        _hover = block;
        HoverChanged?.Invoke(block?.Node);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        HoverChanged?.Invoke(null);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (At(e) is not { } block) return;
        if (e.ClickCount >= 2) BlockDoubleClicked?.Invoke(block.Node); else BlockClicked?.Invoke(block.Node);
        e.Handled = true;
    }
}
