using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GestionCarp.App.ViewModels;
using GestionCarp.Core.Search;

namespace GestionCarp.App.Views;

public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    private SearchViewModel? ViewModel => DataContext as SearchViewModel;

    /// <summary>Ctrl+F / F3: llevar el foco a la caja de búsqueda.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSyntaxClick(object sender, RoutedEventArgs e) => SyntaxPopup.IsOpen = !SyntaxPopup.IsOpen;

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ViewModel?.ClearCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ResultsGrid.Items.Count > 0)
        {
            // Flecha abajo: pasar a los resultados.
            ResultsGrid.SelectedIndex = 0;
            ResultsGrid.UpdateLayout();
            if (ResultsGrid.ItemContainerGenerator.ContainerFromIndex(0) is DataGridRow row) row.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            ResultsGrid.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ResultsGrid.Items.Count > 0)
        {
            ExecuteOnSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? ViewModel?.OpenLocationCommand : ViewModel?.OpenCommand, firstIfNone: true);
            e.Handled = true;
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (e.Key == Key.Enter)
        {
            ExecuteOnSelection(ctrl ? vm.OpenLocationCommand : vm.OpenCommand);
            e.Handled = true;
        }
        else if (e.Key == Key.C && ctrl)
        {
            ExecuteOnSelection(shift ? vm.CopyPathCommand : vm.CopyNameCommand);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    private void ExecuteOnSelection(ICommand? command, bool firstIfNone = false)
    {
        if (command is null) return;
        object parameter = ResultsGrid.SelectedItems.Count > 0 ? ResultsGrid.SelectedItems
            : firstIfNone && ResultsGrid.Items.Count > 0 ? ResultsGrid.Items[0]! : ResultsGrid.SelectedItems;
        if (command.CanExecute(parameter)) command.Execute(parameter);
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: SearchResultRow }) ExecuteOnSelection(ViewModel?.OpenCommand);
    }

    /// <summary>La ordenación se hace en el índice (rápida), no en la tabla.</summary>
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is not { } vm) return;
        var sort = e.Column.SortMemberPath switch
        {
            "Folder" => SearchSort.Path,
            "SizeText" => SearchSort.Size,
            "ModifiedText" => SearchSort.Modified,
            _ => SearchSort.Name,
        };
        vm.SortBy(sort);
        foreach (var column in ResultsGrid.Columns) column.SortDirection = null;
        e.Column.SortDirection = vm.Descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
    }

    private void OnMenuOpen(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.OpenCommand);
    private void OnMenuOpenLocation(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.OpenLocationCommand);
    private void OnMenuCopyPath(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.CopyPathCommand);
    private void OnMenuCopyName(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.CopyNameCommand);
    private void OnMenuSendToRenamer(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.SendToRenamerCommand);
    private void OnMenuExplore(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.ExploreCommand);
}
