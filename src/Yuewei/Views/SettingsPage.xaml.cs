using System.Windows;
using System.Windows.Controls;
using Yuewei.Models;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class SettingsPage : UserControl
{
    private bool _keyVisible;
    private bool _syncingKey;

    public SettingsPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => LoadKey();
        Loaded += (_, _) => LoadKey();
    }

    private SettingsViewModel? Vm => DataContext as SettingsViewModel;

    private void LoadKey()
    {
        if (Vm == null || KeyBox == null) return;
        var key = Vm.State.Settings.ApiKey ?? "";
        _syncingKey = true;
        try
        {
            KeyBox.Password = key;
            KeyBoxPlain.Text = key;
        }
        finally { _syncingKey = false; }
        UpdateKeyCount();
    }

    /// <summary>The masked box drove the change; keep the plain-text twin and the counter in sync.</summary>
    private void OnKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingKey) return;
        _syncingKey = true;
        try { KeyBoxPlain.Text = KeyBox.Password; }
        finally { _syncingKey = false; }
        Vm!.ApiKey = KeyBox.Password;
        UpdateKeyCount();
    }

    private void OnPlainKeyChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingKey) return;
        _syncingKey = true;
        try { KeyBox.Password = KeyBoxPlain.Text; }
        finally { _syncingKey = false; }
        Vm!.ApiKey = KeyBoxPlain.Text;
        UpdateKeyCount();
    }

    /// <summary>Always show how many characters the key has — masked input alone makes that invisible.</summary>
    private void UpdateKeyCount()
    {
        if (KeyCountText == null) return;
        var n = Vm?.State.Settings.ApiKey?.Length ?? 0;
        KeyCountText.Text = n == 0 ? "未填写" : $"已输入 {n} 个字符";
        if (KeyEyeButton != null)
        {
            KeyEyeButton.Content = _keyVisible ? "\uE8A7" : "\uE7B3";
            KeyEyeButton.ToolTip = _keyVisible ? "隐藏明文" : "显示明文";
        }
    }

    private void OnToggleKeyVisibility(object sender, RoutedEventArgs e)
    {
        _keyVisible = !_keyVisible;
        if (_keyVisible)
        {
            KeyBoxPlain.Text = KeyBox.Password;
            KeyBox.Visibility = Visibility.Collapsed;
            KeyBoxPlain.Visibility = Visibility.Visible;
            KeyBoxPlain.Focus();
            KeyBoxPlain.CaretIndex = KeyBoxPlain.Text.Length;
        }
        else
        {
            KeyBox.Password = KeyBoxPlain.Text;
            KeyBoxPlain.Visibility = Visibility.Collapsed;
            KeyBox.Visibility = Visibility.Visible;
        }
        UpdateKeyCount();
    }

    private void OnKeyHelp(object sender, RoutedEventArgs e)
    {        MessageBox.Show(
            "在各服务商控制台创建 API Key：\n\n" +
            "· DeepSeek：platform.deepseek.com → API keys\n" +
            "· 智谱 GLM：open.bigmodel.cn → API Keys\n" +
            "· 月之暗面：platform.moonshot.cn → API Key 管理\n" +
            "· 通义千问：dashscope.console.aliyun.com → API-KEY 管理\n" +
            "· 本地 Ollama：安装后执行 ollama serve，BaseUrl 填 http://127.0.0.1:11434/v1，Key 留空\n\n" +
            "接口地址一般以 /v1 结尾即可，程序会自动补全 /chat/completions。",
            "如何获取 API Key", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnTestConnection(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        // no blocking key warning: the request itself reports "缺少 API Key" clearly
        Vm.TestConnection();
    }

    private void OnOpenAiLog(object sender, RoutedEventArgs e) => Vm?.OpenAiLog();

    private void OnAddSource(object sender, RoutedEventArgs e) => Vm?.AddSource();

    private void OnRemoveSource(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedSource != null) Vm.RemoveSource(Vm.SelectedSource);
    }

    private void OnToggleSource(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is SourceSite site && Vm != null)
        {
            // IsChecked already flipped through the binding; persist the decision.
            Vm.State.MarkDirty("sources");
        }
    }

    private void OnTestSource(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedSource != null) Vm.TestSource(Vm.SelectedSource);
    }

    private void OnAddKeyword(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var before = Vm.Keywords.Count;
        Vm.AddKeyword(NewKeywordBox.Text, NewGroupBox.Text);
        NewKeywordBox.Text = "";
        NewGroupBox.Text = "";

        // v1.1.2: the chip list sits below the fold — scroll the newly added keyword into view
        // so "添加后看不到录入内容" cannot happen again.
        if (Vm.Keywords.Count > before)
        {
            KeywordList.UpdateLayout();
            if (KeywordList.ItemContainerGenerator.ContainerFromIndex(Vm.Keywords.Count - 1) is FrameworkElement chip)
                chip.BringIntoView();
            else
                KeywordList.BringIntoView();
        }
    }

    private void OnRemoveKeyword(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is Keyword k && Vm != null)
            Vm.RemoveKeyword(k);
    }

    private void OnResetKeywords(object sender, RoutedEventArgs e) => Vm?.ResetKeywords();

    private void OnExport(object sender, RoutedEventArgs e) => Vm?.ExportData(IncludeKeysBox.IsChecked == true);

    private void OnImport(object sender, RoutedEventArgs e) => Vm?.ImportData();

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Vm?.OpenDataFolder();

    private void OnSaveAll(object sender, RoutedEventArgs e) => Vm?.SaveNow();
}
