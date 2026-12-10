using System.Windows;
using System.Windows.Controls;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class StudioPage : UserControl
{
    public StudioPage() => InitializeComponent();

    private StudioViewModel? Vm => DataContext as StudioViewModel;

    private void OnAnalyze(object sender, RoutedEventArgs e) => Vm?.Analyze();

    private void OnClear(object sender, RoutedEventArgs e) => Vm?.Clear();

    private void OnCopyResult(object sender, RoutedEventArgs e) => Vm?.CopyResult();

    private void OnViewInbox(object sender, RoutedEventArgs e) => Vm?.ViewInInbox();
}
