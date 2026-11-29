using Avalonia.Controls;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView()
    {
        InitializeComponent();
        Map.HoverChanged += n => (DataContext as ExplorerViewModel)?.OnMapHover(n);
        Map.BlockClicked += n => (DataContext as ExplorerViewModel)?.OnMapClicked(n);
        Map.BlockDoubleClicked += n => (DataContext as ExplorerViewModel)?.OnMapDoubleClicked(n);
    }

    /// <summary>Clic derecho en el árbol: etiquetas y mostrar en la carpeta.</summary>
    private void OnTreeContext(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not ExplorerViewModel vm || vm.Selected is not { } item) return;
        var menu = new ContextMenu();
        menu.Items.Add(GestionCarp.Desktop.Infrastructure.Tags.BuildMenu(new[] { item.Node.FullPath }));
        var show = new MenuItem { Header = GestionCarp.Core.Localization.L.T("exp_open_explorer") };
        show.Click += (_, _) => GestionCarp.Desktop.Infrastructure.Platform.ShowInFolder(item.Node.FullPath);
        menu.Items.Add(show);
        menu.Open(Tree);
        e.Handled = true;
    }

    /// <summary>Pestaña del panel derecho (para las capturas: 0 exportar, 1 estadísticas, 2 vista previa, 3 mapa, 4 cambios).</summary>
    public void ShowPanel(int index) => RightTabs.SelectedIndex = index;
}
