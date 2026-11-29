using System.Windows.Controls;
using System.Windows.Input;
using GestionCarp.App.ViewModels;

namespace GestionCarp.App.Views;

public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    /// <summary>Enter en la búsqueda rápida: abre Buscar con lo escrito.</summary>
    private void OnQuickKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not HomeViewModel vm) return;
        if (vm.QuickSearchCommand.CanExecute(null)) vm.QuickSearchCommand.Execute(null);
        e.Handled = true;
    }
}
