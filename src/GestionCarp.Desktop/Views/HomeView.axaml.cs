using Avalonia.Controls;
using Avalonia.Input;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop.Views;

public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    private void OnQuickKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not HomeViewModel vm) return;
        if (vm.QuickSearchCommand.CanExecute(null)) vm.QuickSearchCommand.Execute(null);
        e.Handled = true;
    }
}
