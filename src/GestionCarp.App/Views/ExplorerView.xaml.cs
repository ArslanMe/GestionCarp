using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GestionCarp.App.ViewModels;

namespace GestionCarp.App.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView() => InitializeComponent();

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
