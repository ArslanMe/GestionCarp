using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GestionCarp.App.ViewModels;

namespace GestionCarp.App.Views;

public partial class CleanupView : UserControl
{
    public CleanupView() => InitializeComponent();

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: CleanupItemViewModel } && DataContext is CleanupViewModel vm
            && vm.OpenLocationCommand.CanExecute(null))
            vm.OpenLocationCommand.Execute(null);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not CleanupViewModel vm || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        string? folder = paths.Select(p => Directory.Exists(p) ? p : Path.GetDirectoryName(p)).FirstOrDefault(p => p is not null);
        if (folder is not null) vm.Start(folder);
    }
}
