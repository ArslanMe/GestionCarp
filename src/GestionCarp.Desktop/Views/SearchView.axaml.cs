using Avalonia.Controls;
using Avalonia.Input;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop.Views;

public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private SearchViewModel? ViewModel => DataContext as SearchViewModel;

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ViewModel?.ClearCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Down && Results.ItemCount > 0) { Results.SelectedIndex = 0; Results.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && ViewModel is { } vm && Results.ItemCount > 0)
        {
            if (Results.SelectedIndex < 0) Results.SelectedIndex = 0;
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? vm.OpenFolderCommand : vm.OpenCommand).Execute(null);
            e.Handled = true;
        }
    }

    private void OnResultsKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        if (e.Key == Key.Enter) { (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? vm.OpenFolderCommand : vm.OpenCommand).Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { FocusSearch(); e.Handled = true; }
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.OpenCommand.Execute(null);
}
