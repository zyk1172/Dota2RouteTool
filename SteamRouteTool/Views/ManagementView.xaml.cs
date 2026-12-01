using System.Windows.Controls;

namespace SteamRouteTool.Views;

public partial class ManagementView : UserControl
{
    public ManagementView() => InitializeComponent();
    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }
}
