using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SteamRouteTool.Models;
using SteamRouteTool.ViewModels;

namespace SteamRouteTool.Views;

public partial class DiagnosticsView : UserControl
{
    bool canceledDestinationSelection;
    bool confirmedDestinationSelection;

    public DiagnosticsView() => InitializeComponent();

    void DestinationOpened(object sender, EventArgs e)
    {
        canceledDestinationSelection = false;
        confirmedDestinationSelection = false;
    }

    void DestinationKeyDown(object sender, KeyEventArgs e)
    {
        if (!DiagnosticDestination.IsDropDownOpen) { return; }
        if (e.Key == Key.Escape) { canceledDestinationSelection = true; }
        if (e.Key == Key.Enter) { confirmedDestinationSelection = true; }
    }

    void DestinationItemMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (DiagnosticDestination.IsDropDownOpen) { confirmedDestinationSelection = true; }
    }

    void DestinationClosed(object sender, EventArgs e)
    {
        if (confirmedDestinationSelection && !canceledDestinationSelection) { ConfirmSelectedDestination(); }
    }

    void DestinationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticDestination.IsDropDownOpen) { confirmedDestinationSelection = true; return; }
        if (DiagnosticDestination.IsKeyboardFocusWithin) { ConfirmSelectedDestination(); }
    }

    void ConfirmSelectedDestination()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (DataContext is not DiagnosticsViewModel diagnostics || DiagnosticDestination.SelectedItem is not Destination selected) { return; }
            diagnostics.SelectedDestination = selected;
            diagnostics.ConfirmDestinationSelection();
        });
    }

    void OpenSnapshotActions(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) { return; }
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
