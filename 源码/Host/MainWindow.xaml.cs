using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShiKe.Services;
using ShiKe.Services.Help;
using ShiKe.Services.Updates;

namespace ShiKe.Host;

public partial class MainWindow : Window
{
    private const string GuideUrl = "https://open.cancanneed.top/guide.html";
    private const string FeedbackUrl = "https://docs.qq.com/form/page/DZkpVa05VSEtUZkhT";

    private readonly ToolRegistry _registry;
    private readonly ToolHost _host;
    private readonly bool _offerElevation;
    private bool _elevationOffered;
    private readonly Dictionary<string, FrameworkElement> _pages = [];
    private ITool? _currentTool;
    private string? _bottomAdUrl;
    private bool _restoringGradientSpeed;

    public MainWindow(ToolRegistry registry, ToolHost host, bool offerElevation = false)
    {
        InitializeComponent();
        _offerElevation = offerElevation;
        Title = GetStartupTitle();
        // 高 DPI / 小工作区时缩到可见范围；三栏各自滚动，避免窗口底部落到屏幕外。
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        _registry = registry;
        _host = host;
        GradientSpeed.Value = host.GradientSpeed;
        GradientSpeed.ValueChanged += GradientSpeed_ValueChanged;
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshStatus(); };
        ContentRendered += (_, _) => OfferElevationOnce();

        // 导航绑定注册表，注册顺序 = 导航顺序
        ToolList.ItemsSource = registry.Tools;
        ToolList.DisplayMemberPath = nameof(ITool.Name);
        ToolList.SelectedIndex = 0; // 默认选中第一个抽屉
        BottomAdButton.Click += BottomAdButton_Click;
    }

    private static string GetStartupTitle() => AdminLaunchPolicy.Query() switch
    {
        StartupElevation.Administrator => "拾刻 · 以管理员身份运行",
        StartupElevation.StandardUser => "拾刻 · 非管理员身份运行",
        _ => "拾刻 · 运行权限未能确认",
    };

    private void OfferElevationOnce()
    {
        if (_elevationOffered || !_offerElevation) return;
        _elevationOffered = true;
        SaveAdminChoice(alwaysRequestElevation: false);
        var result = ThemedMessageBox.Show(this,
            "拾刻当前不是以管理员身份运行。\n\n" +
            "如果游戏也以管理员身份运行，拾刻可能读不到物品或发不出按键。\n\n" +
            "点击「确定」后，Windows 会请求提权。确认成功后，拾刻会记住你的选择，之后双击时直接请求管理员权限。" +
            "可在设置中关闭。点击「取消」按当前权限继续。",
            "运行权限", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel);
        if (result != MessageBoxResult.OK) return;
        if (AdminLaunchPolicy.RelaunchAsAdministrator() is { } message)
        {
            Diag.Log($"[启动] {message}");
            ReportElevationStatus(message);
            return;
        }
        SaveAdminChoice(alwaysRequestElevation: true);
        Application.Current.Shutdown();
    }

    internal void ReportElevationStatus(string message) => StatusText.Text = message;

    private void SaveAdminChoice(bool alwaysRequestElevation)
    {
        try { _host.SaveAdminStartup(new(PromptShown: true, AlwaysRequestElevation: alwaysRequestElevation)); }
        catch (StorageException error) { Diag.Log($"[启动] 无法保存管理员启动设置: {error.Message}"); }
    }

    private void GradientSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_restoringGradientSpeed) return;
        try { _host.SaveGradientSpeed((int)args.NewValue); }
        catch (StorageException error)
        {
            _restoringGradientSpeed = true;
            try { GradientSpeed.Value = _host.GradientSpeed; }
            finally { _restoringGradientSpeed = false; }
            NotificationService.ShowConfigurationError(error.Message, this);
        }
    }

    // ── 导航 ──

    private void ToolList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ToolList.SelectedItem is not ITool tool)
            return;

        // 切走通知
        try { _currentTool?.OnDeactivate(); }
        catch (StorageException error)
        {
            NotificationService.ShowConfigurationError(error.Message, this);
        }
        _currentTool = tool;

        // 懒加载：首次选中创建页面，后续复用缓存
        if (!_pages.TryGetValue(tool.Id, out var page))
        {
            page = tool.CreatePage();
            _pages[tool.Id] = page;
        }

        ToolContent.Content = page;
        tool.OnActivate();
        RefreshStatus();
    }

    /// <summary>
    /// 底栏只显示游戏进程锁定状态（2026-11-13 决策）：未锁定给出引导，锁定后显示进程名。
    /// 工具运行状态不再进底栏——游戏在前台时本窗口被遮住，常驻状态看不到；
    /// 状态数据仍写入 ToolStatusStore，供页面与用例读取。
    /// </summary>
    public void RefreshStatus()
    {
        var target = _host.Foreground.TargetProcess;
        StatusText.Text = string.IsNullOrWhiteSpace(target)
            ? "尚未锁定游戏进程，请先在设置中选择目标进程"
            : $"已锁定: {target}";
    }

    // ── 广告 ──

    /// <summary>
    /// 应用广告数据（对齐 Python _update_ads）：
    /// 内容下方横幅：全部 top 广告（多条），无则"广告位招租"占位。
    /// 横幅右侧：第一条 bottom 广告。服务端字段和链接行为保持。
    /// 注：服务器 style 是 Qt CSS，WPF 不兼容，统一用默认链接样式。
    /// </summary>
    public void ApplyAds(List<AdItem> ads)
    {
        TopAdPanel.Children.Clear();

        var topAds = ads.Where(a => a.Location == "top" && a.Type == "text" && !string.IsNullOrWhiteSpace(a.Text)).ToList();
        if (topAds.Count == 0)
        {
            TopAdPanel.Children.Add(MakeAdPlaceholder());
        }
        else
        {
            foreach (var ad in topAds)
            {
                if (ad.Type != "text")
                    continue;
                var btn = new Button
                {
                    Content = ad.Text,
                    Style = (Style)FindResource("LinkButton"),
                    FontSize = 12,
                    MaxWidth = 500,
                    Margin = new Thickness(0, 0, 16, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (!string.IsNullOrEmpty(ad.Link))
                {
                    var url = ad.Link;
                    btn.Click += (_, _) => OpenBrowser(url);
                }
                TopAdPanel.Children.Add(btn);
            }
        }

        var bottomAd = ads.FirstOrDefault(a => a.Location == "bottom" && a.Type == "text" && !string.IsNullOrWhiteSpace(a.Text));
        if (bottomAd is { Type: "text" })
        {
            BottomAdButton.Content = bottomAd.Text;
            BottomAdButton.Visibility = Visibility.Visible;
            _bottomAdUrl = string.IsNullOrWhiteSpace(bottomAd.Link) ? null : bottomAd.Link;
        }
        else
        {
            BottomAdButton.Content = "广告位招租";
            BottomAdButton.Visibility = Visibility.Collapsed;
            _bottomAdUrl = null;
        }
    }

    private Border MakeAdPlaceholder() => new()
    {
        BorderBrush = (Brush)FindResource("CardBorder"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 2, 6, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "广告位招租", Foreground = (Brush)FindResource("TextSecondary"), FontSize = 12 },
    };

    private void BottomAdButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bottomAdUrl is not null) OpenBrowser(_bottomAdUrl);
    }

    // ── 链接 ──

    private void GuideButton_Click(object sender, RoutedEventArgs e) => OpenBrowser(GuideUrl);

    private void FaqButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FaqWindow { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.ShowDialog();
    }

    private void ReleaseNotesHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        try { new ReleaseNotesHistoryWindow(this).ShowDialog(); }
        catch (Exception error) when (error is InvalidDataException or System.Text.DecoderFallbackException)
        {
            Diag.Log($"[历史更新公告] {error.Message}");
            ThemedMessageBox.Show(this, "无法读取内置的更新公告。", "更新公告", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FeedbackButton_Click(object sender, RoutedEventArgs e) => OpenBrowser(FeedbackUrl);

    private void OpenBrowser(string url)
    {
        if (!BrowserLauncher.TryOpen(url, out var error))
            ThemedMessageBox.Show(this, error, "无法打开网页", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
