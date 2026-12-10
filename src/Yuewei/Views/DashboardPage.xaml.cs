using System.Windows.Controls;
using Yuewei.Controls;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class DashboardPage : UserControl
{
    public DashboardPage() => InitializeComponent();

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    private void OnRunAll(object sender, System.Windows.RoutedEventArgs e)
    {
        var r = Vm?.Root;
        if (r != null && r.RunAllCommand.CanExecute(null)) r.RunAllCommand.Execute(null);
    }

    private void OnAnalyzePending(object sender, System.Windows.RoutedEventArgs e)
    {
        var r = Vm?.Root;
        if (r != null && r.AnalyzePendingCommand.CanExecute(null)) r.AnalyzePendingCommand.Execute(null);
    }

    private void OnGenerateDigest(object sender, System.Windows.RoutedEventArgs e)
    {
        var r = Vm?.Root;
        if (r != null && r.GenerateDigestCommand.CanExecute(null)) r.GenerateDigestCommand.Execute(null);
    }

    private void OnCardSelected(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is ArticleCard card && Vm != null && card.Article != null)
            Vm.ShowInInbox(card.Article.Model);
    }

    private void OnOpenInbox(object sender, System.Windows.RoutedEventArgs e) => Vm?.NavigateToInbox();

    private void OnOpenSettings(object sender, System.Windows.RoutedEventArgs e) => Vm?.NavigateToSettings();
}
