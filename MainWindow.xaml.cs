using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;
using Windows.UI.Text;

namespace DocumentWorkbench;

internal enum ReaderMode { Source, Translation, Comparison }

internal sealed record QuotedRow(ImportedFile File, int Number, string? Original, string? Translation)
{
    internal string Title => $"引用 · {File.Name} · 第 {Number} 行";
    internal string Preview => string.Join("\n", new[] { Original, Translation }.OfType<string>());
}

public sealed class ImportedFile
{
    internal ImportedFile(string path)
    {
        Path = path;
        byte[] color = System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" => [40, 86, 214],
            ".pdf" => [181, 53, 65],
            _ => [79, 93, 115],
        };
        IconBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, color[0], color[1], color[2]));
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public Brush IconBrush { get; }
}

public sealed class ReaderRow
{
    internal ReaderRow(EngineRow row, ReaderMode mode, int number)
    {
        Number = number;
        Kind = row.Kind;
        Original = row.Original;
        Translation = row.Translation;
        SourceVisibility = mode == ReaderMode.Translation ? Visibility.Collapsed : Visibility.Visible;
        TranslationVisibility = mode == ReaderMode.Source ? Visibility.Collapsed : Visibility.Visible;
        SourceWidth = new GridLength(SourceVisibility == Visibility.Visible ? 1 : 0, GridUnitType.Star);
        TranslationWidth = new GridLength(TranslationVisibility == Visibility.Visible ? 1 : 0, GridUnitType.Star);
        DividerThickness = new Thickness(0, 0, mode == ReaderMode.Comparison ? 1 : 0, 0);
        FontSize = row.Kind == "heading" ? 18 : 15;
        Weight = row.Kind is "heading" or "page" ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    public string Original { get; }
    public string Translation { get; }
    internal int Number { get; }
    internal string Kind { get; }
    public Visibility SourceVisibility { get; }
    public Visibility TranslationVisibility { get; }
    public GridLength SourceWidth { get; }
    public GridLength TranslationWidth { get; }
    public Thickness DividerThickness { get; }
    public double FontSize { get; }
    public FontWeight Weight { get; }
}

public sealed partial class MainWindow : Window
{
    private const string DefaultEndpoint = "https://api.openai.com/v1";
    private readonly BackendClient engine = new();
    private readonly ObservableCollection<ImportedFile> files = [];
    private ModelSettings settings = new(
        Environment.GetEnvironmentVariable("TRANSLATION_BASE_URL") ?? DefaultEndpoint,
        Environment.GetEnvironmentVariable("TRANSLATION_MODEL") ?? "", "", "utf-8-sig", "");
    private ImportedFile? activeFile;
    private DocumentSnapshot? document;
    private QuotedRow? quoteDraft;
    private ReaderMode mode = ReaderMode.Source;
    private bool busy;
    private bool synchronizingSelection;
    private bool initialized;

    public MainWindow()
    {
        InitializeComponent();
        FileList.ItemsSource = files;
        PreviewList.AddHandler(UIElement.TappedEvent, new TappedEventHandler(PreviewList_Tapped), true);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDragRegion);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Workbench.ico"));
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 23, 32, 51);
        AppWindow.TitleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 85, 98, 122);
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(1450, workArea.Width - 48);
        int height = Math.Min(900, workArea.Height - 44);
        AppWindow.Resize(new SizeInt32(width, height));
        AppWindow.Move(new PointInt32(workArea.X + (workArea.Width - width) / 2, workArea.Y + (workArea.Height - height) / 2));
        Closed += (_, _) => engine.Dispose();
        SetMode(ReaderMode.Source);
        RefreshUi();
        AddMessage("导入文档后，可以在这里切换文件、翻译、总结或提问。\n例如：翻译成英文并生成双语对照。");
    }

    private async void Root_Loaded(object sender, RoutedEventArgs e)
    {
        if (initialized)
            return;
        initialized = true;
        string[] initialFiles = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (initialFiles.Length > 0)
            await RunAsync(() => AddFilesAsync(initialFiles));
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        FilesColumn.Width = new GridLength(width < 1050 ? 157 : 217);
        ChatColumn.Width = new GridLength(Math.Clamp(width * 0.265, 245, 380));
        bool stackActions = width - FilesColumn.Width.Value - ChatColumn.Width.Value < 510;
        Grid.SetColumn(DocumentActions, stackActions ? 0 : 1);
        Grid.SetRow(DocumentActions, stackActions ? 1 : 0);
        Grid.SetColumnSpan(DocumentActions, stackActions ? 2 : 1);
        DocumentActions.HorizontalAlignment = stackActions ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (busy)
            return;
        busy = true;
        Notice.IsOpen = false;
        RefreshUi();
        try
        {
            await work();
        }
        catch (Exception error)
        {
            Notice.Message = error.Message;
            Notice.IsOpen = true;
            AddMessage(error.Message);
        }
        finally
        {
            busy = false;
            Activity.IsActive = false;
            Activity.Visibility = Visibility.Collapsed;
            RefreshUi();
        }
    }

    private void RefreshUi()
    {
        bool hasDocument = document is not null;
        FilesHint.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FileList.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FileList.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy && hasDocument;
        TranslateButton.IsEnabled = !busy && hasDocument;
        SummaryButton.IsEnabled = !busy && hasDocument;
        BilingualButton.IsEnabled = !busy && document?.Translated == true;
        SettingsButton.IsEnabled = !busy;
        SendButton.IsEnabled = !busy;
        UpdateQuoteButton();
        DocumentTitle.Text = activeFile is null ? "文档预览" : Path.GetFileNameWithoutExtension(activeFile.Path);
        ChatContext.Text = activeFile?.Name ?? "请选择文件";
    }

    private void SetMode(ReaderMode requested)
    {
        mode = requested;
        SourceMode.IsChecked = mode == ReaderMode.Source;
        TranslationMode.IsChecked = mode == ReaderMode.Translation;
        ComparisonMode.IsChecked = mode == ReaderMode.Comparison;
        bool source = mode != ReaderMode.Translation;
        bool translation = mode != ReaderMode.Source;
        OriginalColumn.Width = new GridLength(source ? 1 : 0, GridUnitType.Star);
        TranslationColumn.Width = new GridLength(translation ? 1 : 0, GridUnitType.Star);
        OriginalHeader.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        TranslationHeader.Visibility = translation ? Visibility.Visible : Visibility.Collapsed;
        TranslationHeading.Text = document?.Translated == true ? $"译文 · {document.Target}" : "译文";

        bool showRows = document is not null && (mode != ReaderMode.Translation || document.Translated);
        PreviewList.ItemsSource = showRows ? document!.Rows.Select((row, index) => new ReaderRow(row, mode, index + 1)).ToArray() : null;
        ReaderEmpty.Visibility = showRows ? Visibility.Collapsed : Visibility.Visible;
        ReaderHint.Text = document is null
            ? activeFile is null ? "导入文件后可在这里查看正文" : "请尝试重新打开该文件"
            : "翻译完成后，译文会显示在这里";
        StatusText.Text = document?.Pages > 0 ? $"共 {document.Pages} 页" : document is null ? "" : "已加载正文";
    }

    private void ShowProgress(string text)
    {
        StatusText.Text = text;
        Activity.Visibility = Visibility.Visible;
        Activity.IsActive = true;
    }

    private void AddMessage(string message, bool user = false, ImportedFile? source = null, QuotedRow? quote = null)
    {
        var content = new StackPanel { Spacing = 5 };
        content.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            LineHeight = 23,
            Foreground = (Brush)Root.Resources["InkBrush"],
        });
        if (quote is not null)
        {
            content.Children.Add(new TextBlock
            {
                Text = quote.Title,
                FontSize = 12,
                Foreground = (Brush)Root.Resources["AccentBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(new TextBlock
            {
                Text = quote.Preview,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextSelectionEnabled = true,
            });
        }
        if (source is not null)
        {
            var open = new HyperlinkButton { Content = "查看原文", Padding = new Thickness(0, 2, 0, 2) };
            open.Click += async (_, _) => await RunAsync(() => SelectAsync(source, ReaderMode.Source));
            content.Children.Add(open);
        }
        var bubble = new Border
        {
            Child = content,
            Padding = new Thickness(12, 9, 12, 9),
            Margin = user ? new Thickness(24, 0, 0, 0) : new Thickness(0, 0, 18, 0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(user ? Windows.UI.Color.FromArgb(255, 222, 234, 255) : Windows.UI.Color.FromArgb(255, 241, 243, 247)),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        ChatMessages.Children.Add(bubble);
        AutomationProperties.SetName(bubble, user ? "你的消息" : "助手回复");
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => ChatScroll.ChangeView(null, ChatScroll.ScrollableHeight, null, true));
    }

    private async Task PickFilesAsync()
    {
        var picker = new FileOpenPicker(AppWindow.Id)
        {
            CommitButtonText = "导入文件",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        foreach (string extension in new[] { ".docx", ".pdf", ".txt" })
            picker.FileTypeFilter.Add(extension);
        var picked = await picker.PickMultipleFilesAsync();
        if (picked is not null)
            await AddFilesAsync(picked.Select(file => file.Path));
    }

    private async Task AddFilesAsync(IEnumerable<string> paths)
    {
        ImportedFile? first = null;
        foreach (string path in paths)
        {
            string fullPath = Path.GetFullPath(path);
            if (Path.GetExtension(fullPath).ToLowerInvariant() is not (".docx" or ".pdf" or ".txt") || !File.Exists(fullPath))
            {
                AddMessage($"无法导入「{Path.GetFileName(fullPath)}」。请选择可读取的 Word、PDF 或 TXT 文件。");
                continue;
            }
            ImportedFile? item = files.FirstOrDefault(file => string.Equals(file.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                item = new ImportedFile(fullPath);
                files.Add(item);
            }
            first ??= item;
        }
        if (first is not null)
            await SelectAsync(first);
    }

    private async Task SelectAsync(ImportedFile file, ReaderMode? requested = null)
    {
        bool same = ReferenceEquals(activeFile, file);
        activeFile = file;
        synchronizingSelection = true;
        try
        {
            FileList.SelectedItem = file;
            FileList.ScrollIntoView(file);
        }
        finally
        {
            synchronizingSelection = false;
        }
        if (!same)
        {
            SetQuoteDraft(null);
            document = null;
            SetMode(ReaderMode.Source);
        }
        RefreshUi();
        ShowProgress("正在读取正文…");
        try
        {
            document = await engine.SendAsync<DocumentSnapshot>(new { op = "load", path = file.Path, encoding = settings.Encoding });
        }
        catch
        {
            document = null;
            SetMode(ReaderMode.Source);
            throw;
        }
        SetMode(requested ?? (document.Translated ? ReaderMode.Comparison : ReaderMode.Source));
    }

    private ImportedFile RequireFile() => activeFile ?? throw new InvalidOperationException("请先导入并选中要操作的文件。");

    private async Task TranslateAsync(string? target = null, bool bilingual = false, bool export = false)
    {
        ImportedFile file = RequireFile();
        if (string.IsNullOrWhiteSpace(target))
            target = (LanguageChoice.SelectedItem as ComboBoxItem)?.Content as string ?? "简体中文";
        ShowProgress("正在翻译…");
        document = await engine.SendAsync<DocumentSnapshot>(new
        {
            op = "translate", path = file.Path, encoding = settings.Encoding, config = settings, target, bilingual,
        }, ShowProgress);
        SetMode(ReaderMode.Comparison);
        AddMessage($"已生成「{file.Name}」的{target}译文。可以在中间逐段对照。", source: file);
        if (export)
            await ExportAsync(bilingual ? "bilingual" : "translation");
    }

    private async Task ReviewAsync(string text, bool summary, QuotedRow? quote)
    {
        ImportedFile file = RequireFile();
        ShowProgress(summary ? "正在生成摘要…" : "正在查阅正文…");
        AnswerResult result = await engine.SendAsync<AnswerResult>(new
        {
            op = "review", path = file.Path, encoding = settings.Encoding, config = settings, text, summary,
            selection = quote is null ? null : new { quote.Number, quote.Original, quote.Translation },
        });
        if (quote is not null && ReferenceEquals(quote, quoteDraft))
            SetQuoteDraft(null);
        StatusText.Text = summary ? "已生成摘要" : "已回答文档问题";
        AddMessage(result.Answer, source: file);
    }

    private async Task ExportAsync(string exportMode)
    {
        ImportedFile file = RequireFile();
        if (exportMode == "current")
        {
            exportMode = mode switch
            {
                ReaderMode.Comparison when document?.Translated == true => "bilingual",
                ReaderMode.Translation => "translation",
                _ => "source",
            };
        }
        if (exportMode != "source" && document?.Translated != true)
            throw new InvalidOperationException("请先生成译文，再导出翻译结果。");
        string label = exportMode switch { "source" => "原文", "bilingual" => "双语", _ => "译文" };
        var picker = new FileSavePicker(AppWindow.Id)
        {
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(file.Path)}.{label}",
            CommitButtonText = $"导出{label}",
            DefaultFileExtension = ".md",
        };
        picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
        var destination = await picker.PickSaveFileAsync();
        if (destination is null)
            return;
        ExportResult result = await engine.SendAsync<ExportResult>(new
        {
            op = "export", path = file.Path, encoding = settings.Encoding, output = destination.Path, mode = exportMode,
        });
        StatusText.Text = $"已导出 {Path.GetFileName(result.Output)}";
        AddMessage($"已导出{label}\n{result.Output}");
    }

    private async Task ExecuteChatAsync(string text, QuotedRow? quote = null)
    {
        DialogueAction action = await engine.SendAsync<DialogueAction>(new { op = "route", text, files = files.Select(file => file.Path).ToArray() });
        QuotedRow? attached = action.Kind is "summary" or "question" ? quote : null;
        AddMessage(text, user: true, quote: attached);
        if (attached is not null && !string.Equals(attached.File.Path, action.File ?? activeFile?.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("引用来自另一份文件。请先移除该引用，或切换到引用所在的文件后再发送。");
        if (action.Kind == "help")
        {
            AddMessage(action.Help);
            return;
        }
        if (action.Kind == "list")
        {
            AddMessage(files.Count == 0 ? "文件列表为空。可以说「导入文件」。" : string.Join("\n", files.Select(file => $"• {file.Name}{(file == activeFile ? "（当前）" : "")}")));
            return;
        }
        if (action.Kind == "import")
        {
            await PickFilesAsync();
            return;
        }
        if (action.File is not null)
        {
            ImportedFile? named = files.FirstOrDefault(file => string.Equals(file.Path, action.File, StringComparison.OrdinalIgnoreCase));
            if (named is not null && !ReferenceEquals(activeFile, named))
                await SelectAsync(named);
        }

        ImportedFile file = RequireFile();
        switch (action.Kind)
        {
            case "view_source":
                await SelectAsync(file, ReaderMode.Source);
                AddMessage($"已显示「{file.Name}」的原文。");
                break;
            case "view_translation":
                await SelectAsync(file, ReaderMode.Translation);
                if (document?.Translated != true)
                    throw new InvalidOperationException("这份文件还没有译文。可以说「翻译成英文」。");
                AddMessage($"已显示「{file.Name}」的译文。");
                break;
            case "view_comparison":
                await SelectAsync(file, ReaderMode.Comparison);
                if (document?.Translated != true)
                    throw new InvalidOperationException("这份文件还没有译文。可以说「翻译成英文」。");
                AddMessage($"已显示「{file.Name}」的原文和译文对照。");
                break;
            case "translate":
                await TranslateAsync(action.Target, action.Bilingual ?? false, action.Export.Length > 0);
                break;
            case "export":
                await ExportAsync(action.Export);
                break;
            case "summary":
            case "question":
                await ReviewAsync(text, action.Kind == "summary", attached);
                break;
            default:
                AddMessage(action.Help);
                break;
        }
    }

    private async Task OpenSettingsAsync()
    {
        var baseUrl = new TextBox { Header = "接口地址", Text = settings.BaseUrl };
        var model = new TextBox { Header = "模型名称", PlaceholderText = "OpenAI 默认使用 gpt-5.4-mini", Text = settings.Model };
        var password = new PasswordBox { Header = "API 密钥", PlaceholderText = "可沿用环境变量", Password = settings.ApiKey };
        var encoding = new TextBox { Header = "TXT 编码", Text = settings.Encoding };
        var glossary = new TextBox { Header = "术语表（JSON）", Text = settings.Glossary, PlaceholderText = "可选" };
        var chooseGlossary = new Button { Content = "选择术语表" };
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
        var content = new StackPanel { Spacing = 9, MinWidth = 330 };
        content.Children.Add(new TextBlock { Text = "翻译、摘要和问答会向所配置的接口发送正文。密钥仅用于本次运行。", TextWrapping = TextWrapping.Wrap });
        foreach (UIElement element in new UIElement[] { baseUrl, model, password, encoding, glossary, chooseGlossary })
            content.Children.Add(element);
        var dialog = new ContentDialog
        {
            Title = "模型与文件设置",
            XamlRoot = Root.XamlRoot,
            RequestedTheme = ElementTheme.Light,
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 540 },
            PrimaryButtonText = "应用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        string address = baseUrl.Text.Trim().TrimEnd('/');
        if (address.Length == 0)
            address = DefaultEndpoint;
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            throw new InvalidOperationException("请填写有效的 HTTP 或 HTTPS 接口地址。");
        string key = password.Password.Trim();
        if (address != settings.BaseUrl.TrimEnd('/') && key == settings.ApiKey)
            key = "";
        string newEncoding = string.IsNullOrWhiteSpace(encoding.Text) ? "utf-8-sig" : encoding.Text.Trim();
        bool reload = newEncoding != settings.Encoding && activeFile is not null && Path.GetExtension(activeFile.Path).Equals(".txt", StringComparison.OrdinalIgnoreCase);
        settings = new ModelSettings(address, model.Text.Trim(), key, newEncoding, glossary.Text.Trim());
        if (reload)
            await SelectAsync(activeFile!);
    }

    private async Task SendComposerAsync()
    {
        QuotedRow? attached = quoteDraft;
        if (busy || (attached is null && string.IsNullOrWhiteSpace(Composer.Text)))
            return;
        string text = Composer.Text.Trim();
        if (text.Length == 0)
            text = "请解释这段内容。";
        Composer.Text = "";
        await RunAsync(() => ExecuteChatAsync(text, attached));
    }

    private void SetQuoteDraft(QuotedRow? quote)
    {
        quoteDraft = quote;
        QuoteDraft.Visibility = quote is null ? Visibility.Collapsed : Visibility.Visible;
        QuoteTitle.Text = quote?.Title ?? "";
        QuotePreview.Text = quote?.Preview ?? "";
    }

    private QuotedRow? SelectedQuote()
    {
        if (activeFile is null || PreviewList.SelectedItem is not ReaderRow row || row.Kind == "page")
            return null;
        string? original = row.SourceVisibility == Visibility.Visible && !string.IsNullOrWhiteSpace(row.Original) ? row.Original : null;
        string? translation = row.TranslationVisibility == Visibility.Visible && !string.IsNullOrWhiteSpace(row.Translation) ? row.Translation : null;
        return original is null && translation is null ? null : new QuotedRow(activeFile, row.Number, original, translation);
    }

    private void UpdateQuoteButton() => QuoteButton.IsEnabled = !busy && SelectedQuote() is not null;

    private void PreviewList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateQuoteButton();

    private void PreviewList_Tapped(object sender, TappedRoutedEventArgs e)
    {
        for (DependencyObject? element = e.OriginalSource as DependencyObject; element is not null && element != PreviewList; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListViewItem { Content: ReaderRow row })
            {
                PreviewList.SelectedItem = row;
                break;
            }
        }
    }

    private void QuoteButton_Click(object sender, RoutedEventArgs e)
    {
        QuotedRow? quote = SelectedQuote();
        if (quote is null)
            return;
        SetQuoteDraft(quote);
        Composer.Focus(FocusState.Programmatic);
    }

    private void RemoveQuote_Click(object sender, RoutedEventArgs e) => SetQuoteDraft(null);

    private async void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!synchronizingSelection && FileList.SelectedItem is ImportedFile file && !ReferenceEquals(file, activeFile))
            await RunAsync(() => SelectAsync(file));
    }

    private async void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (activeFile is not null)
            await RunAsync(() =>
            {
                Process.Start(new ProcessStartInfo(activeFile.Path) { UseShellExecute = true });
                return Task.CompletedTask;
            });
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e) => await RunAsync(PickFilesAsync);
    private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await RunAsync(OpenSettingsAsync);
    private async void TranslateButton_Click(object sender, RoutedEventArgs e) => await RunAsync(() => TranslateAsync());
    private async void ExportButton_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ExportAsync("current"));
    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendComposerAsync();
    private async void SummaryButton_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ExecuteChatAsync("总结这份文件"));
    private async void BilingualButton_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ExecuteChatAsync("导出双语译文"));
    private void SourceMode_Click(object sender, RoutedEventArgs e) => SetMode(ReaderMode.Source);
    private void TranslationMode_Click(object sender, RoutedEventArgs e) => SetMode(ReaderMode.Translation);
    private void ComparisonMode_Click(object sender, RoutedEventArgs e) => SetMode(ReaderMode.Comparison);

    private async void OpenAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        await RunAsync(PickFilesAsync);
    }

    private async void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        await RunAsync(() => ExportAsync("current"));
    }

    private async void SendAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        await SendComposerAsync();
    }
}
