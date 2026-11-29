using System.Collections;
using Avalonia;
using Avalonia.Controls;

namespace GestionCarp.Desktop.Views;

public partial class PlanList : UserControl
{
    public static readonly StyledProperty<IEnumerable?> ItemsProperty = AvaloniaProperty.Register<PlanList, IEnumerable?>(nameof(Items));

    public PlanList()
    {
        InitializeComponent();
        this.GetObservable(ItemsProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<IEnumerable?>(v => List.ItemsSource = v));
    }

    public IEnumerable? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
}
