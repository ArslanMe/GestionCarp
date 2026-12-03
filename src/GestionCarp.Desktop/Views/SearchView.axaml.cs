using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop.Views;

public partial class SearchView : UserControl
{
    private SearchViewModel? _subscribed;
    private bool _previewShown;

    public SearchView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_subscribed is not null) _subscribed.PropertyChanged -= OnViewModelChanged;
            _subscribed = ViewModel;
            if (_subscribed is not null) _subscribed.PropertyChanged += OnViewModelChanged;
            UpdatePreviewColumns();
        };
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchViewModel.ShowPreview)) UpdatePreviewColumns();
    }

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
        if (ViewModel is not { } vm) return;
        // El menú actúa sobre la fila pulsada (que se selecciona), no sobre la que estuviera seleccionada antes.
        var clicked = (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as ResultRow;
        if (clicked is not null) vm.Selected = clicked;
        if ((clicked ?? vm.Selected) is not { } row) return;
        var menu = new ContextMenu();
        var open = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_open") };
        open.Click += (_, _) => vm.Open(row);
        var show = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_open_location") };
        show.Click += (_, _) => vm.ShowInFolder(row);
        var copy = new MenuItem { Header = GestionCarp.Core.Localization.L.T("search_copy_path") };
        copy.Click += async (_, _) => await GestionCarp.Desktop.Infrastructure.Dialogs.CopyTextAsync(row.FullPath);
        menu.Items.Add(open);
        menu.Items.Add(show);
        menu.Items.Add(copy);
        menu.Items.Add(new Separator());
        menu.Items.Add(GestionCarp.Desktop.Infrastructure.Tags.BuildMenu(new[] { row.FullPath }));
        menu.Open(Results);
        e.Handled = true;
    }

    /// <summary>Abre o cierra la columna de la vista previa con el ancho que el usuario le dio.</summary>
    private void UpdatePreviewColumns()
    {
        var column = Body.ColumnDefinitions[2];
        bool show = ViewModel?.ShowPreview == true;
        if (show == _previewShown && column.Width.Value > 0 == show) return;
        if (show)
        {
            column.MinWidth = 240;
            column.Width = new GridLength(Math.Clamp(App.Settings.SearchPreviewWidth, 240, 1200));
            Body.ColumnDefinitions[1].Width = new GridLength(8);
            _previewShown = true;
        }
        else
        {
            SaveLayout();
            _previewShown = false;
            column.MinWidth = 0;
            column.Width = new GridLength(0);
            Body.ColumnDefinitions[1].Width = new GridLength(0);
        }
    }

    /// <summary>Guarda el ancho de la vista previa (se llama al cerrarla y al cerrar la ventana).</summary>
    public void SaveLayout()
    {
        var column = Body.ColumnDefinitions[2];
        if (_previewShown && column.ActualWidth >= 240) App.Settings.SearchPreviewWidth = column.ActualWidth;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.OpenCommand.Execute(null);
}
