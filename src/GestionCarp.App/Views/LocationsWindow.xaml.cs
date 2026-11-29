using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using GestionCarp.App.Services;
using GestionCarp.Core.Localization;

namespace GestionCarp.App.Views;

/// <summary>Dónde busca la pestaña «Buscar», si se indexan las USB y qué carpetas se excluyen.</summary>
public partial class LocationsWindow : Window
{
    private readonly ObservableCollection<string> _roots;

    /// <param name="customRoots">Null = todas las unidades fijas (automático).</param>
    public LocationsWindow(IReadOnlyList<string>? customRoots, bool includeRemovable, IEnumerable<string> excludes)
    {
        InitializeComponent();
        _roots = new ObservableCollection<string>(customRoots ?? SearchIndexService.FixedDrives());
        RootList.ItemsSource = _roots;
        AutoFixed.IsChecked = customRoots is null or { Count: 0 };
        Removable.IsChecked = includeRemovable;
        ExcludeBox.Text = string.Join(Environment.NewLine, excludes);
        OnAutoChanged(this, new RoutedEventArgs());
    }

    /// <summary>Null si se eligió «todas las unidades fijas».</summary>
    public IReadOnlyList<string>? CustomRoots => AutoFixed.IsChecked == true ? null : _roots.ToList();

    public bool IncludeRemovable => Removable.IsChecked == true;

    public IReadOnlyList<string> Excludes => ExcludeBox.Text
        .Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.Length > 0)
        .ToList();

    private void OnAutoChanged(object sender, RoutedEventArgs e) => CustomPanel.IsEnabled = AutoFixed.IsChecked != true;

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (Dialogs.PickFolder(L.T("dup_pick")) is { } folder && !_roots.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _roots.Add(folder);
    }

    private void OnAddDrives(object sender, RoutedEventArgs e)
    {
        foreach (var drive in SearchIndexService.FixedDrives())
            if (!_roots.Contains(drive, StringComparer.OrdinalIgnoreCase)) _roots.Add(drive);
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (RootList.SelectedItem is string root) _roots.Remove(root);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (AutoFixed.IsChecked != true && _roots.Count == 0)
        {
            Dialogs.Info(L.T("search_locations_empty"));
            return;
        }
        DialogResult = true;
    }
}
