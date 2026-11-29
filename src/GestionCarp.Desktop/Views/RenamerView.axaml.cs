using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using GestionCarp.Desktop.ViewModels;

namespace GestionCarp.Desktop.Views;

public partial class RenamerView : UserControl
{
    public RenamerView()
    {
        InitializeComponent();
        // Arrastrar archivos o carpetas desde el gestor de archivos.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
#pragma warning disable CS0618 // Data/GetFiles siguen funcionando en Avalonia 11 (la API nueva cambia entre versiones).
            if (DataContext is not RenamerViewModel vm || e.Data.GetFiles() is not { } items) return;
#pragma warning restore CS0618
            var paths = items.Select(i => i.TryGetLocalPath()).Where(p => p is not null).Select(p => p!).ToList();
            vm.AddPaths(paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p) : new[] { p }));
        });
    }
}
