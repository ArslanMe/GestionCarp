using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using GestionCarp.App.Services;
using GestionCarp.Core.Localization;

namespace GestionCarp.App.Views;

/// <summary>Dónde busca la pestaña «Buscar» y qué carpetas se excluyen.</summary>
public partial class LocationsWindow : Window
{
    private readonly ObservableCollection<string> _roots;

    public LocationsWindow(IEnumerable<string> roots, IEnumerable<string> excludes)
    {
        InitializeComponent();
        _roots = new ObservableCollection<string>(roots);
        RootList.ItemsSource = _roots;
        ExcludeBox.Text = string.Join(Environment.NewLine, excludes);
    }

    public IReadOnlyList<string> Roots => _roots;

    public IReadOnlyList<string> Excludes => ExcludeBox.Text
        .Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.Length > 0)
        .ToList();

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (Dialogs.PickFolder(L.T("dup_pick")) is { } folder && !_roots.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _roots.Add(folder);
    }

    private void OnAddDrives(object sender, RoutedEventArgs e)
    {
        foreach (var drive in SearchIndexService.DefaultRoots())
            if (!_roots.Contains(drive, StringComparer.OrdinalIgnoreCase)) _roots.Add(drive);
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (RootList.SelectedItem is string root) _roots.Remove(root);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_roots.Count == 0)
        {
            Dialogs.Info(L.T("search_locations_empty"));
            return;
        }
        DialogResult = true;
    }
}
