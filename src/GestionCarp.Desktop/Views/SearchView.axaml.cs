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
        if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.Alt && ViewModel is { } v) { v.ShowPreview = !v.ShowPreview; e.Handled = true; }
        else if (e.Key == Key.Escape) { ViewModel?.ClearCommand.Execute(null); e.Handled = true; }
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

    /// <summary>Clic derecho en un resultado: abrir, mostrar en la carpeta, copiar ruta y etiquetas.</summary>
    private void OnResultsContext(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is not { } vm || vm.Selected is not { } row) return;
        var menu = new ContextMenu();
        var open = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_open") };
        open.Click += (_, _) => vm.OpenCommand.Execute(null);
        var show = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_open_location") };
        show.Click += (_, _) => vm.OpenFolderCommand.Execute(null);
        var copy = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_copy_path") };
        copy.Click += (_, _) => vm.CopyPathCommand.Execute(null);
        menu.Items.Add(open);
        menu.Items.Add(show);
        menu.Items.Add(copy);
        menu.Items.Add(new Separator());
        menu.Items.Add(GestionCarp.Desktop.Infrastructure.Tags.BuildMenu(new[] { row.FullPath }));
        menu.Open(Results);
        e.Handled = true;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.OpenCommand.Execute(null);
}
