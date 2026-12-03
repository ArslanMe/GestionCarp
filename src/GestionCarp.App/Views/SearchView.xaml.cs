using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GestionCarp.App.ViewModels;
using GestionCarp.App.Services;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;

namespace GestionCarp.App.Views;

public partial class SearchView : UserControl
{
    public SearchView()
    {
        InitializeComponent();
        ResultsGrid.ContextMenu.Items.Add(TagService.BuildMenu(() =>
            ResultsGrid.SelectedItems.OfType<SearchResultRow>().Select(r => r.FullPath).ToList()));
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } vm)
            {
                vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SearchViewModel.ShowPreview)) UpdatePreviewColumns(); };
                UpdatePreviewColumns();
            }
        };
    }

    /// <summary>Abre o cierra la columna de la vista previa (conservando el ancho que el usuario le dio).</summary>
    private void UpdatePreviewColumns()
    {
        bool show = ViewModel?.ShowPreview == true;
        PreviewSplitColumn.Width = new GridLength(show ? 8 : 0);
        if (show)
        {
            PreviewColumn.MinWidth = 260;
            PreviewColumn.Width = _previewWidth;
        }
        else
        {
            if (PreviewColumn.ActualWidth > 0) RememberPreviewWidth();
            PreviewColumn.MinWidth = 0;
            PreviewColumn.Width = new GridLength(0);
        }
    }

    private GridLength _previewWidth = new(Math.Clamp(App.Settings.SearchPreviewWidth, 260, 1200));

    /// <summary>Al soltar el separador, el ancho se guarda para la próxima vez.</summary>
    private void OnPreviewSplitterDragged(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (PreviewColumn.ActualWidth > 0) RememberPreviewWidth();
    }

    private void RememberPreviewWidth()
    {
        _previewWidth = new GridLength(PreviewColumn.ActualWidth);
        App.Settings.SearchPreviewWidth = PreviewColumn.ActualWidth;
        App.Settings.Save();
    }

    private SearchViewModel? ViewModel => DataContext as SearchViewModel;

    /// <summary>Ctrl+F / F3: llevar el foco a la caja de búsqueda.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Ctrl+D: guardar la búsqueda en favoritas.</summary>
    private void OnViewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ViewModel?.SaveCurrentAsFavorite();
            e.Handled = true;
        }
        else if (e.Key == Key.System && e.SystemKey == Key.P && Keyboard.Modifiers == ModifierKeys.Alt && ViewModel is { } vm)
        {
            vm.ShowPreview = !vm.ShowPreview; // Alt+P, como en Everything
            e.Handled = true;
        }
    }

    private static MenuItem Item(string header, RoutedEventHandler click, string? gesture = null, bool enabled = true)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
        item.Click += click;
        return item;
    }

    private static string Short(string text) => text.Length <= 48 ? text : text[..45] + "…";

    private static void Open(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Menú ⭐: favoritas, guardar la actual y borrar.</summary>
    private void OnFavoritesClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var menu = new ContextMenu();
        foreach (var favorite in vm.Favorites)
        {
            var fav = favorite;
            var item = Item("⭐  " + fav.Name, (_, _) => { vm.Apply(fav.Query, fav.MatchPath); FocusSearch(); }, Short(fav.Query));
            item.ToolTip = fav.Query;
            menu.Items.Add(item);
        }
        if (vm.Favorites.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("fav_save_current"), (_, _) => vm.SaveCurrentAsFavorite(), "Ctrl+D", vm.Query.Trim().Length > 0));

        var delete = new MenuItem { Header = L.T("fav_delete"), IsEnabled = vm.Favorites.Count > 0 };
        foreach (var favorite in vm.Favorites)
        {
            var fav = favorite;
            delete.Items.Add(Item(fav.Name, (_, _) => vm.DeleteFavorite(fav)));
        }
        menu.Items.Add(delete);
        menu.Items.Add(Item(L.T("fav_restore"), (_, _) =>
        {
            if (Dialogs.Confirm(L.T("fav_restore_confirm"))) vm.RestoreDefaultFavorites();
        }));
        Open(menu, FavoritesButton);
    }

    /// <summary>Menú 🕘: últimas búsquedas.</summary>
    private void OnHistoryClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var menu = new ContextMenu();
        if (vm.History.Count == 0)
            menu.Items.Add(Item(L.T("shist_empty"), (_, _) => { }, enabled: false));
        foreach (var query in vm.History)
        {
            var q = query;
            menu.Items.Add(Item(Short(q), (_, _) => { vm.Apply(q); FocusSearch(); }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("shist_clear"), (_, _) => vm.ClearHistory(), enabled: vm.History.Count > 0));
        Open(menu, HistoryButton);
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) vm.ShowPreview = !vm.ShowPreview;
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

    /// <summary>
    /// Clic derecho: el menú actúa sobre la fila pulsada. Si ya estaba entre las seleccionadas se respeta la
    /// selección (para abrir o copiar varias); si no, se selecciona solo esa.
    /// </summary>
    private void OnGridRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = FindRow(e.OriginalSource as DependencyObject);
        if (row is null) return;
        if (!row.IsSelected)
        {
            ResultsGrid.SelectedItems.Clear();
            row.IsSelected = true;
        }
        row.Focus();
    }

    /// <summary>Sin ninguna fila (clic en una zona vacía) no se abre el menú.</summary>
    private void OnGridContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ResultsGrid.SelectedItems.Count == 0) e.Handled = true;
    }

    private static DataGridRow? FindRow(DependencyObject? source)
    {
        while (source is not null and not DataGridRow)
            source = source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        return source as DataGridRow;
    }

    private void OnMenuOpen(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.OpenCommand);
    private void OnMenuOpenLocation(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.OpenLocationCommand);
    private void OnMenuCopyPath(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.CopyPathCommand);
    private void OnMenuCopyName(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.CopyNameCommand);
    private void OnMenuSendToRenamer(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.SendToRenamerCommand);
    private void OnMenuExplore(object sender, RoutedEventArgs e) => ExecuteOnSelection(ViewModel?.ExploreCommand);
}
