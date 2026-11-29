using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Tags;

namespace GestionCarp.App.Services;

/// <summary>Etiquetas de colores de toda la app: almacén, menú «🏷 Etiquetas» y colores para pintarlas.</summary>
public static class TagService
{
    private static readonly Dictionary<string, Brush> BrushCache = new();

    public static TagStore Store { get; } = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "etiquetas.json"));

    /// <summary>Al arrancar: las etiquetas siguen a los archivos que renombra o mueve la app, y se olvidan las de lo borrado.</summary>
    public static void Initialize(RenameService service)
    {
        service.FilesChanged += (_, operations) =>
        {
            foreach (var op in operations) Store.Move(op.SourcePath, op.TargetPath);
        };
        // Solo se olvidan las de unidades conectadas (una memoria USB desenchufada conserva las suyas).
        _ = Task.Run(() => Store.Prune(path =>
        {
            string? root = System.IO.Path.GetPathRoot(path);
            return root is null || !Directory.Exists(root) || File.Exists(path) || Directory.Exists(path);
        }));
    }

    public static Brush BrushFor(string id)
    {
        if (BrushCache.TryGetValue(id, out var brush)) return brush;
        var color = (Color)ColorConverter.ConvertFromString(Store.Definition(id)?.Color ?? "#94A3B8");
        var solid = new SolidColorBrush(color);
        solid.Freeze();
        return BrushCache[id] = solid;
    }

    /// <summary>Colores de las etiquetas de un elemento (para los puntitos).</summary>
    public static IReadOnlyList<Brush> BrushesFor(string path) => Store.Get(path).Select(BrushFor).ToList();

    /// <summary>Submenú «🏷 Etiquetas» para unos elementos: marcar/desmarcar cada color, quitar todas y cambiar nombres.</summary>
    public static MenuItem BuildMenu(Func<IReadOnlyCollection<string>> paths)
    {
        var root = new MenuItem { Header = L.T("tags_menu") };
        root.Items.Add(new MenuItem()); // para que se vea la flecha; se rellena al abrir
        root.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, root)) return;
            root.Items.Clear();
            var selected = paths();
            foreach (var tag in Store.Definitions)
            {
                var id = tag.Id;
                bool all = selected.Count > 0 && selected.All(p => Store.Has(p, id));
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = BrushFor(id), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                header.Children.Add(new TextBlock { Text = tag.DisplayName, VerticalAlignment = VerticalAlignment.Center });
                var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = all, IsEnabled = selected.Count > 0 };
                item.Click += (_, _) => Store.Toggle(paths(), id);
                root.Items.Add(item);
            }
            root.Items.Add(new Separator());
            var clear = new MenuItem { Header = L.T("tags_clear"), IsEnabled = selected.Any(p => Store.Get(p).Count > 0) };
            clear.Click += (_, _) => Store.Clear(paths());
            root.Items.Add(clear);
            var rename = new MenuItem { Header = L.T("tags_rename") };
            rename.Click += (_, _) => EditNames();
            root.Items.Add(rename);
        };
        return root;
    }

    /// <summary>Ventanita para cambiar el nombre de las etiquetas (el color no cambia).</summary>
    public static void EditNames()
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = L.T("tags_rename_help"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), MaxWidth = 340 });
        var boxes = new Dictionary<string, TextBox>();
        foreach (var tag in Store.Definitions)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var dot = new Ellipse { Width = 12, Height = 12, Fill = BrushFor(tag.Id), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            var box = new TextBox { Text = tag.DisplayName, MinWidth = 220 };
            row.Children.Add(box);
            boxes[tag.Id] = box;
            panel.Children.Add(row);
        }
        var ok = new Button { Content = L.T("dlg_ok"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 8, 6, 0) };
        var cancel = new Button { Content = L.T("btn_cancel"), IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 8, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var window = new Window
        {
            Title = L.T("tags_rename_title"),
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        window.SetResourceReference(Control.BackgroundProperty, "WindowBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        if (Application.Current.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
        ok.Click += (_, _) => window.DialogResult = true;
        if (window.ShowDialog() != true) return;
        foreach (var (id, box) in boxes)
        {
            var def = Store.Definition(id)!;
            string defaultName = new TagDefinition { Id = id }.DisplayName;
            Store.Rename(id, box.Text.Trim() == defaultName ? null : box.Text);
        }
    }
}
