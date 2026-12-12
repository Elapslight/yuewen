using System.Windows;

namespace Yuewei.Views;

/// <summary>Small modal for a custom publish-date crawl range (v1.3.0).
/// Either end may be empty; at least one is required.</summary>
public partial class CrawlDateRangeDialog : Window
{
    public CrawlDateRangeDialog(string? from, string? to)
    {
        InitializeComponent();
        if (DateTime.TryParse(from, out var f)) StartPicker.SelectedDate = f.Date;
        if (DateTime.TryParse(to, out var t)) EndPicker.SelectedDate = t.Date;
    }

    public string FromDate { get; private set; } = "";
    public string ToDate { get; private set; } = "";

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        var from = StartPicker.SelectedDate?.Date;
        var to = EndPicker.SelectedDate?.Date;
        if (from == null && to == null)
        {
            ErrorText.Text = "请至少选择一个日期（开始或结束）。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (from is { } f && to is { } t && f > t) (from, to) = (to, f);
        FromDate = from?.ToString("yyyy-MM-dd") ?? "";
        ToDate = to?.ToString("yyyy-MM-dd") ?? "";
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
