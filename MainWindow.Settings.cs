using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace DocumentWorkbench;

public sealed partial class MainWindow
{
    private async Task OpenSettingsAsync()
    {
        var baseUrl = new TextBox { Header = "接口地址", Text = settings.BaseUrl };
        var model = new TextBox { Header = "模型名称", Text = settings.Model, PlaceholderText = "OpenAI 默认使用 gpt-5.4-mini" };
        var password = new PasswordBox { Header = "API Key", Password = settings.ApiKey, PlaceholderText = "可沿用环境变量" };
        var encoding = new TextBox { Header = "TXT 编码", Text = settings.Encoding };
        var glossary = new TextBox { Header = "术语表（JSON）", Text = settings.Glossary, PlaceholderText = "可选" };
        var chooseGlossary = new Button { Content = "选择术语表" };
        var test = new Button { Content = "测试连接" };
        var testing = new ProgressRing { IsActive = false, Width = 19, Height = 19, Visibility = Visibility.Collapsed };
        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { test, testing } };
        var feedback = new InfoBar { IsClosable = false };
        var modelPanel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                baseUrl, model, password, testRow, feedback,
                new TextBlock { Text = "测试只发送一条简短请求。API Key 仅用于本次运行。", TextWrapping = TextWrapping.Wrap },
                encoding, glossary, chooseGlossary,
            },
        };

        var send = ShortcutBox("发送对话", ShortcutSettings.ChatChoices, shortcuts.Send);
        var line = ShortcutBox("对话换行", ShortcutSettings.ChatChoices, shortcuts.NewLine);
        var import = ShortcutBox("导入文件", ShortcutSettings.ImportChoices, shortcuts.Import);
        var export = ShortcutBox("导出文件", ShortcutSettings.ExportChoices, shortcuts.Export);
        var shortcutFeedback = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var reset = new Button { Content = "恢复默认" };
        reset.Click += (_, _) =>
        {
            send.SelectedItem = ShortcutSettings.Default.Send;
            line.SelectedItem = ShortcutSettings.Default.NewLine;
            import.SelectedItem = ShortcutSettings.Default.Import;
            export.SelectedItem = ShortcutSettings.Default.Export;
            shortcutFeedback.IsOpen = false;
        };
        var shortcutPanel = new StackPanel { Spacing = 10, Children = { send, line, import, export, reset, shortcutFeedback } };
        var modelTab = new PivotItem { Header = "模型与文件", Content = SettingsScroll(modelPanel) };
        var shortcutTab = new PivotItem { Header = "快捷键", Content = SettingsScroll(shortcutPanel) };
        var tabs = new Pivot { MinWidth = 365, MaxWidth = 430, Items = { modelTab, shortcutTab } };
        var dialog = new ContentDialog
        {
            Title = "设置", XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Light,
            Content = tabs, PrimaryButtonText = "应用", CloseButtonText = "取消",
        };

        ModelSettings ReadModelSettings()
        {
            string address = baseUrl.Text.Trim().TrimEnd('/');
            if (address.Length == 0)
                address = DefaultEndpoint;
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")
                || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
                throw new InvalidOperationException("接口地址须为 HTTP 或 HTTPS 地址，且不能包含账号、查询参数或片段。");
            string key = password.Password.Trim();
            if (key == settings.ApiKey && Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out Uri? previous)
                && (uri.Scheme != previous.Scheme || !uri.Authority.Equals(previous.Authority, StringComparison.OrdinalIgnoreCase)))
                key = "";
            string textEncoding = string.IsNullOrWhiteSpace(encoding.Text) ? "utf-8-sig" : encoding.Text.Trim();
            return new ModelSettings(address, model.Text.Trim(), key, textEncoding, glossary.Text.Trim());
        }

        void ShowConnectionResult(bool connected, string message)
        {
            feedback.Severity = connected ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            feedback.Title = connected ? "连接成功" : "连接失败";
            feedback.Message = message;
            feedback.IsOpen = true;
        }

        baseUrl.TextChanged += (_, _) => feedback.IsOpen = false;
        model.TextChanged += (_, _) => feedback.IsOpen = false;
        password.PasswordChanged += (_, _) => feedback.IsOpen = false;
        bool closed = false;
        test.Click += async (_, _) =>
        {
            feedback.IsOpen = false;
            testing.IsActive = true;
            testing.Visibility = Visibility.Visible;
            test.IsEnabled = baseUrl.IsEnabled = model.IsEnabled = password.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            try
            {
                ConnectionResult result = await engine.SendAsync<ConnectionResult>(new { op = "test_connection", config = ReadModelSettings() });
                if (!closed)
                    ShowConnectionResult(true, $"模型 {result.Model} 已返回响应。");
            }
            catch (Exception error)
            {
                if (!closed)
                    ShowConnectionResult(false, error.Message);
            }
            finally
            {
                if (!closed)
                {
                    testing.IsActive = false;
                    testing.Visibility = Visibility.Collapsed;
                    test.IsEnabled = baseUrl.IsEnabled = model.IsEnabled = password.IsEnabled = dialog.IsPrimaryButtonEnabled = true;
                }
            }
        };
        chooseGlossary.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker(AppWindow.Id);
                picker.FileTypeFilter.Add(".json");
                var result = await picker.PickSingleFileAsync();
                if (result is not null)
                    glossary.Text = result.Path;
            }
            catch (Exception error) { AddMessage(error.Message); }
        };

        bool reload = false;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            ModelSettings updated;
            try
            {
                updated = ReadModelSettings();
            }
            catch (InvalidOperationException error)
            {
                args.Cancel = true;
                tabs.SelectedItem = modelTab;
                ShowConnectionResult(false, error.Message);
                return;
            }
            var keys = new ShortcutSettings((string)send.SelectedItem, (string)line.SelectedItem,
                (string)import.SelectedItem, (string)export.SelectedItem);
            try
            {
                if (!keys.IsValid())
                    throw new InvalidOperationException("请为发送和换行选择不同的快捷键。");
                if (keys != shortcuts)
                    keys.Save();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                args.Cancel = true;
                tabs.SelectedItem = shortcutTab;
                shortcutFeedback.Message = error.Message;
                shortcutFeedback.IsOpen = true;
                return;
            }
            reload = updated.Encoding != settings.Encoding && activeFile is not null
                && Path.GetExtension(activeFile.Path).Equals(".txt", StringComparison.OrdinalIgnoreCase);
            settings = updated;
            shortcuts = keys;
            ApplyShortcuts();
        };
        await dialog.ShowAsync();
        closed = true;
        if (reload)
            await SelectAsync(activeFile!);
    }

    private static ScrollViewer SettingsScroll(UIElement content) => new()
    {
        Content = content, MaxHeight = 485, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    private static ComboBox ShortcutBox(string header, string[] choices, string selected) => new()
    {
        Header = header, ItemsSource = choices, SelectedItem = selected, MinWidth = 185,
    };
}
