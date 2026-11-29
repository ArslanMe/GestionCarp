using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GestionCarp.App.ViewModels;

namespace GestionCarp.App.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView()
    {
        InitializeComponent();
        Map.BlockClicked += node => (DataContext as ExplorerViewModel)?.OnMapClicked(node);
        Map.BlockDoubleClicked += node => (DataContext as ExplorerViewModel)?.OnMapDoubleClicked(node);
        Map.HoverChanged += node => (DataContext as ExplorerViewModel)?.OnMapHover(node);
        Map.BlockRightClicked += ShowMapMenu;

        // Clic derecho en el árbol: etiquetas y abrir en el Explorador de Windows.
        var treeMenu = new ContextMenu();
        treeMenu.Items.Add(GestionCarp.App.Services.TagService.BuildMenu(() => (DataContext as ExplorerViewModel)?.SelectedPaths ?? System.Array.Empty<string>()));
        var openItem = new MenuItem { Header = GestionCarp.Core.Localization.L.T("exp_open_explorer") };
        openItem.Click += (_, _) => { if (DataContext is ExplorerViewModel vm && vm.OpenInExplorerCommand.CanExecute(null)) vm.OpenInExplorerCommand.Execute(null); };
        treeMenu.Opened += (_, _) => openItem.Header = GestionCarp.Core.Localization.L.T("exp_open_explorer");
        treeMenu.Items.Add(openItem);
        Tree.ContextMenu = treeMenu;
        // El clic derecho también selecciona el elemento (como en el Explorador de Windows).
        Tree.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is System.Windows.DependencyObject source)
            {
                var item = FindParent<TreeViewItem>(source);
                if (item is not null) { item.IsSelected = true; item.Focus(); }
            }
        };
    }

    /// <summary>Menú del clic derecho en un bloque del mapa.</summary>
    private void ShowMapMenu(GestionCarp.Core.Tree.TreeNode node)
    {
        if (DataContext is not ExplorerViewModel vm) return;
        var menu = new ContextMenu { PlacementTarget = Map };
        var open = new MenuItem { Header = GestionCarp.Core.Localization.L.T("map_open_location") };
        open.Click += (_, _) => vm.OpenMapLocation(node);
        var select = new MenuItem { Header = GestionCarp.Core.Localization.L.T("map_select") };
        select.Click += (_, _) => vm.OnMapClicked(node);
        var zoom = new MenuItem { Header = GestionCarp.Core.Localization.L.T("map_zoom_in") };
        zoom.Click += (_, _) => vm.OnMapDoubleClicked(node);
        menu.Items.Add(open);
        menu.Items.Add(select);
        menu.Items.Add(zoom);
        menu.IsOpen = true;
    }

    private void OnChangeDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is ExplorerViewModel vm && ChangesGrid.SelectedItem is ChangeRow row && vm.OpenChangeCommand.CanExecute(row))
            vm.OpenChangeCommand.Execute(row);
    }

    private static T? FindParent<T>(System.Windows.DependencyObject child) where T : System.Windows.DependencyObject
    {
        while (child is not null and not T) child = System.Windows.Media.VisualTreeHelper.GetParent(child);
        return child as T;
    }

    /// <summary>Al seleccionar desde el mapa, el árbol se desplaza hasta el elemento.</summary>
    private void OnTreeItemSelected(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem item) item.BringIntoView();
        e.Handled = true;
    }

    /// <summary>Ctrl+F / F3: ir al filtro del árbol.</summary>
    public void FocusFilter()
    {
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    private void OnFilterKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && DataContext is ExplorerViewModel vm)
        {
            vm.TreeFilter = "";
            e.Handled = true;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not ExplorerViewModel vm || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        string? folder = paths.Select(p => Directory.Exists(p) ? p : Path.GetDirectoryName(p)).FirstOrDefault(p => p is not null);
        if (folder is null) return;
        vm.RootPath = folder;
        _ = vm.ScanAsync();
    }
}
