using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GestionCarp.App.Services;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Series;

namespace GestionCarp.App.Views;

/// <summary>Busca una serie en TVMaze y descarga sus títulos de episodios.</summary>
public partial class ShowSearchWindow : Window
{
    private sealed record ResultItem(ShowInfo Show)
    {
        public string Title => Show.Year is int year ? $"{Show.Name} ({year})" : Show.Name;

        public string Details => string.Join(" · ", new[] { Show.Network, Show.Language, Show.Status }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private bool _busy;

    public ShowSearchWindow(string initialQuery)
    {
        InitializeComponent();
        QueryBox.Text = initialQuery;
        Loaded += async (_, _) =>
        {
            QueryBox.Focus();
            QueryBox.SelectAll();
            if (initialQuery.Trim().Length > 0) await SearchAsync();
        };
    }

    public ShowInfo? SelectedShow { get; private set; }

    private ShowInfo? Current => (Results.SelectedItem as ResultItem)?.Show;

    private async void OnSearch(object sender, RoutedEventArgs e) => await SearchAsync();

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => SearchButton.IsEnabled = !_busy && QueryBox.Text.Trim().Length > 0;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UseButton.IsEnabled = !_busy && Current is not null;

    private async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Current is not null) await UseAsync();
    }

    private async void OnUse(object sender, RoutedEventArgs e) => await UseAsync();

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        StatusText.Text = status;
        SearchButton.IsEnabled = !busy && QueryBox.Text.Trim().Length > 0;
        UseButton.IsEnabled = !busy && Current is not null;
        Cursor = busy ? Cursors.Wait : null;
    }

    private async Task SearchAsync()
    {
        string query = QueryBox.Text.Trim();
        if (query.Length == 0 || _busy) return;
        SetBusy(true, L.T("show_searching"));
        try
        {
            var shows = await TvMazeService.SearchAsync(query);
            Results.ItemsSource = shows.Select(s => new ResultItem(s)).ToList();
            if (shows.Count > 0) Results.SelectedIndex = 0;
            SetBusy(false, shows.Count == 0 ? L.T("show_none") : L.F("show_found", shows.Count));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            SetBusy(false, L.F("show_error", ex.Message));
        }
    }

    private async Task UseAsync()
    {
        var show = Current;
        if (show is null || _busy) return;
        SetBusy(true, L.T("show_loading_eps"));
        try
        {
            var guide = await TvMazeService.GetGuideAsync(show.Id, show.Name);
            if (guide.Count == 0)
            {
                SetBusy(false, L.T("show_no_episodes"));
                return;
            }
            SelectedShow = show;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            SetBusy(false, L.F("show_error", ex.Message));
        }
    }
}
