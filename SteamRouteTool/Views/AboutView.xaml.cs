using System.Windows;
using System.Windows.Controls;
using SteamRouteTool.Services;

namespace SteamRouteTool.Views;

public partial class AboutView : UserControl
{
    public string VersionText { get; } = $"v{typeof(AboutView).Assembly.GetName().Version?.ToString(3)}";

    public AboutView() => InitializeComponent();

    void OpenProject(object sender, RoutedEventArgs args) => Shell.Open("https://github.com/zyk1172/Dota2RouteTool");
}
