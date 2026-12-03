using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Wpf.Ui.Animations;

namespace SteamRouteTool.Views;

public partial class ManagementView : UserControl
{
    public ManagementView() => InitializeComponent();

    public void FocusSearch()
    {
        if (IsLoaded) { FocusSearchBox(); }
        else { Loaded += FocusSearchWhenLoaded; }
    }

    void FocusSearchWhenLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= FocusSearchWhenLoaded;
        FocusSearchBox();
    }

    void FocusSearchBox() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    });

    void RelayAddressesVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && SystemParameters.ClientAreaAnimation)
            TransitionAnimationProvider.ApplyTransition(sender, Transition.FadeIn, 180);
    }
}
