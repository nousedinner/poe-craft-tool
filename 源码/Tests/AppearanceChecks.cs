using System.Text.Json.Nodes;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShiKe.Host;
using ShiKe.Services;
using ShiKe.Themes;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.Craft;
using ShiKe.Tools.Hideout;
using ShiKe.Tools.KeyLoop;
using ShiKe.Tools.Potion;
using ShiKe.Tools.Settings;

// 实际创建 WPF 页面并走原选择/编辑/切页事件；不注册热键、不联网、不发送输入。
internal static partial class AppearanceChecks
{
    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckWindow(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(30)), "WPF 外观检查超时");
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    private static void CheckWindow()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/拾刻;component/Themes/DefaultTheme.xaml", UriKind.Relative),
        });
        // ToolHost 默认目录属于本次测试程序集；断言隔离，再暂存三个文件的原字节。
        var registry = new ToolRegistry();
        var host = new ToolHost(registry);
        Require(host.Storage.DataDir.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) &&
                AppContext.BaseDirectory.Contains("内部用例", StringComparison.Ordinal), "界面验证必须使用内部用例目录");
        var originals = new[] { "settings.json", "rules.json", "coordinates.json",
            Path.Combine("presets", "appearance-check-baseline.json"), Path.Combine("presets", "appearance-check-limit.json") }.ToDictionary(
            name => Path.Combine(host.Storage.DataDir, name),
            name => File.Exists(Path.Combine(host.Storage.DataDir, name)) ? File.ReadAllBytes(Path.Combine(host.Storage.DataDir, name)) : null);
        MainWindow? window = null;
        var craft = new CraftTool();
        var clicker = new ClickerTool();
        var keyLoop = new KeyLoopTool();
        var potion = new PotionTool();
        var hideout = new HideoutTool();
        var settings = new SettingsTool(craft, clicker, keyLoop, hideout);
        ITool[] tools = [craft, clicker, keyLoop, potion, hideout, settings];
        try
        {
            host.Storage.SaveSettings(new JsonObject { ["host"] = new JsonObject { ["gradient_speed"] = 3 } });
            host.Storage.SaveRules(JsonNode.Parse("""
                {"mode":3,"single_currency":"chaos","primary_hit_count":2,"secondary_hit_count":1,
                 "primary_affixes":["最大生命","移动速度"],"secondary_affixes":["火焰抗性"],"exclude_affixes":["反射"]}
                """)!.AsObject());
            host.Storage.SavePreset("appearance-check-baseline", JsonNode.Parse("""
                {"primary_hit_count":2,"secondary_hit_count":1,"primary_affixes":["最大生命","移动速度"],
                 "secondary_affixes":["火焰抗性"],"exclude_affixes":["反射"]}
                """)!.AsObject());
            host.Storage.SavePreset("appearance-check-limit", JsonNode.Parse("""
                {"primary_hit_count":3,"secondary_hit_count":3,"primary_affixes":["生命","护甲","闪避"],
                 "secondary_affixes":["火抗","冰抗","电抗"],"exclude_affixes":[]}
                """)!.AsObject());
            host.Storage.SaveCoordinates(new Dictionary<string, Point>
            {
                ["item"] = new(840, 360), [Currency.Alteration] = new(420, 330),
                [Currency.Augmentation] = new(470, 330), [Currency.Regal] = new(520, 330),
            });
            craft.DelayMs = 55;
            craft.Mode2ScourAlch = true;
            craft.UseExalt = true;
            foreach (var tool in tools) { registry.Register(tool); tool.Initialize(host); }
            settings.LoadSettings(JsonSerializer.SerializeToElement(host.Storage.LoadSettings()["host"]));
            hideout.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
            potion.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
            keyLoop.Slots[0].Enabled = true;
            keyLoop.Slots[1].DelaySeconds = 0.16;
            window = new MainWindow(registry, host) { ShowActivated = false, ShowInTaskbar = false };
            var settingsBeforeShow = File.ReadAllBytes(Path.Combine(host.Storage.DataDir, "settings.json"));
            CheckFirstFrameSwitches(window, window.Show);
            Console.WriteLine($"INFO 本次窗口标题: {window.Title}");
            Require(Find<Slider>(window, "GradientSpeed").Value == 3, "窗口首次显示必须恢复保存的速度");
            Require(File.ReadAllBytes(Path.Combine(host.Storage.DataDir, "settings.json")).SequenceEqual(settingsBeforeShow), "初始化外观不应额外写盘");
            var nav = Find<ListBox>(window, "ToolList");
            CheckNavigationSelectionDoesNotChangeMeasure(window, nav);
            var content = Find<ContentPresenter>(window, "ToolContent");
            var page = (CraftPage)content.Content;
            var expectedBody = Bounds(Find<FrameworkElement>(page, "PageBody"), window);
            var expectedHeader = Bounds(Find<Grid>(page, "PageHeader"), window);
            var firstSwitch = Find<ToggleButton>(page, "EnableToolSwitch");
            var firstTrack = (Border)firstSwitch.Template.FindName("Track", firstSwitch);
            var expectedTrack = Bounds(firstTrack, window);
            CheckPageFrame(page, window, expectedBody, expectedHeader, expectedTrack);
            Require(nav.Items.Count == tools.Length, "导航应包含全部注册工具");
            Require(Find<RadioButton>(page, "Mode3Radio").IsChecked == true, "原规则模式应恢复");
            Require(Find<RadioButton>(page, "SingleChaosRadio").IsChecked == true &&
                    Find<RadioButton>(page, "SingleAlterationRadio").IsChecked != true,
                    "持久保存的混沌石应恢复到相应的互斥开关");
            Require(Find<ToggleButton>(page, "ExaltCheck").IsChecked == true, "原崇高选项应恢复");
            Require(Find<Slider>(page, "DelaySlider").Value == 55, "原延迟应恢复");
            CheckColumns(page);
            CheckSwitchHitArea(Find<ToggleButton>(page, "EnableToolSwitch"));
            var delay = Find<Slider>(page, "DelaySlider");
            var previousDelay = delay.Value;
            Slider.IncreaseLarge.Execute(null, delay);
            Require(delay.Value > previousDelay, "新滑块模板必须保留轨道步进命令");
            delay.Value = previousDelay;
            var presets = Find<ComboBox>(page, "PresetCombo");
            presets.IsDropDownOpen = true;
            Pump();
            var popup = (Popup)presets.Template.FindName("PART_Popup", presets);
            Require(popup.IsOpen && Descendants(popup.Child).OfType<ComboBoxItem>().Count() == presets.Items.Count,
                    "预设下拉框必须能真实展开并呈现选项");
            presets.IsDropDownOpen = false;
            Snapshot(window, "T11-WPF-Mode3.png");
            CheckInteractiveSwitchAnimation();
            presets.SelectedItem = "appearance-check-limit";
            Pump();
            Require(Find<RadioButton>(page, "PrimaryHit3").IsChecked == true &&
                    Find<RadioButton>(page, "SecondaryHit3").IsChecked == true,
                    "加载3+3预设应原样恢复数量，编辑阶段不显示超限提示");
            presets.SelectedItem = "appearance-check-baseline";
            Pump();
            CheckCraftSelections(page, craft, window, host);
            CheckCompactRuleLayout(page, craft, window);
            CheckModeOptionsLayout(page, window);

            var panels = new[] { "ModePanel", "CurrencyPanel", "RulesPanel" }.Select(name => Find<Border>(page, name)).ToArray();
            Require(panels.All(panel => panel.Background is LinearGradientBrush { IsFrozen: false }),
                "面板应拥有独立可动画的画刷：" + string.Join(", ", panels.Select(panel =>
                    $"{panel.Name}={panel.Background?.GetType().Name}, palette={FlowingGradient.GetPaletteBrush(panel) is not null}, loaded={panel.IsLoaded}")));
            Require(!ReferenceEquals(panels[0].Background, app.FindResource("ModePanelBackground")), "动画不能改变共享主题资源");
            window.Activate();
            Pump();
            Require(window.IsActive, "隔离窗口未激活，流动检查未完成");
            if (SystemParameters.ClientAreaAnimation)
            {
                Require(panels.All(FlowingGradient.IsAnimating), "窗口激活后渐变应流动");
                var brush = (LinearGradientBrush)panels[0].Background;
                var before = brush.StartPoint;
                Pump(180);
                Require(brush.StartPoint != before, "真实背景画刷应随时间缓慢移动");
                var speedSlider = Find<Slider>(window, "GradientSpeed");
                speedSlider.Value = 0;
                Pump(100);
                CheckRestoredSpeed(host, 0);
                Require(panels.All(panel => !FlowingGradient.IsAnimating(panel)), "速度 0 必须停止全部面板");
                var paused = brush.StartPoint;
                Pump(180);
                Require(brush.StartPoint == paused, "暂停后画刷不能继续移动");
                speedSlider.Value = 1;
                Pump(100);
                var slowBefore = brush.StartPoint;
                Pump(180);
                var slowTravel = (brush.StartPoint - slowBefore).Length;
                speedSlider.Value = 5;
                Pump(100);
                CheckRestoredSpeed(host, 5);
                var fastBefore = brush.StartPoint;
                Pump(180);
                Require((brush.StartPoint - fastBefore).Length > slowTravel * 1.2, "速度 5 应比速度 1 移动更快");
                var visibleBefore = BackgroundPixels(panels[0]);
                Snapshot(window, "T11-WPF-Flow-before.png");
                var pixelChange = 0d;
                // 渐变会往返，首尾可能处于近似位置，取观察窗内多个实际绘制帧。
                for (var sample = 0; sample < 4; sample++)
                {
                    Pump(400);
                    var visibleAfter = BackgroundPixels(panels[0]);
                    var change = visibleBefore.Zip(visibleAfter, (left, right) => Math.Abs(left - right)).Average();
                    pixelChange = Math.Max(pixelChange, change);
                }
                Snapshot(window, "T11-WPF-Flow-after.png");
                Console.WriteLine($"INFO T11 实际背景采样最大平均色阶变化={pixelChange:0.00}");
                Require(pixelChange > 1, "流动必须改变实际渲染背景颜色，不能只有内部坐标变化");
                speedSlider.Value = 2;
                Pump();
                Require(panels.All(FlowingGradient.IsAnimating), "速度恢复后应恢复全部面板");
                var other = new Window { Width = 140, Height = 80, ShowInTaskbar = false, Title = "隔离焦点检查" };
                try
                {
                    other.Show(); other.Activate(); Pump();
                    Require(!window.IsActive && panels.All(FlowingGradient.IsAnimating), "可见但失焦的窗口仍应流动，便于并排观察");
                }
                finally { other.Close(); }
                window.Activate(); Pump();
                Require(panels.All(FlowingGradient.IsAnimating), "恢复窗口焦点不能中断动画");
            }
            else Require(panels.All(panel => !FlowingGradient.IsAnimating(panel)), "必须尊重系统关闭动画的偏好");

            Find<RadioButton>(page, "Mode2Radio").IsChecked = true;
            Pump();
            Require(Find<StackPanel>(page, "Mode2Frame").IsVisible && !Find<StackPanel>(page, "Mode3Frame").IsVisible, "Mode 2 子模式显示错误");
            Require(Find<RadioButton>(page, "Mode2ScourAlch").IsChecked == true, "切模式不能重置子模式");
            CheckCurrencies(page, CraftMode.AltAug);
            Snapshot(window, "T11-WPF-Mode2.png");
            Find<RadioButton>(page, "Mode1Radio").IsChecked = true;
            Pump();
            CheckCurrencies(page, CraftMode.Single);
            Require(!Find<StackPanel>(page, "Mode2Frame").IsVisible && !Find<StackPanel>(page, "Mode3Frame").IsVisible, "Mode 1 不能残留子模式");
            Snapshot(window, "T11-WPF-Mode1.png");
            Find<RadioButton>(page, "Mode3Radio").IsChecked = true;
            Pump();
            CheckCurrencies(page, CraftMode.AltAugRegal);

            Find<RadioButton>(page, "Mode4Radio").IsChecked = true;
            Pump();
            CheckCurrencies(page, CraftMode.Harvest);
            Require(Find<StackPanel>(page, "HarvestAreaSection").IsVisible, "庄园工艺必须显示工艺区域坐标");
            Require(Find<StackPanel>(page, "HarvestBenchSection").IsVisible, "庄园工艺必须显示工艺按钮坐标");
            Require(!Find<StackPanel>(page, "ItemCoordSection").IsVisible,
                    "庄园工艺的物品在工艺台内，不能沿用背包的装备坐标");
            Require(!Find<StackPanel>(page, "Mode2Frame").IsVisible && !Find<StackPanel>(page, "Mode3Frame").IsVisible,
                    "庄园工艺不能残留子模式");
            Snapshot(window, "T11-WPF-Harvest.png");
            Find<RadioButton>(page, "Mode3Radio").IsChecked = true;
            Pump();
            Require(!Find<StackPanel>(page, "HarvestBenchSection").IsVisible, "切回 Mode 3 必须隐藏工艺按钮坐标");
            Require(!Find<StackPanel>(page, "HarvestAreaSection").IsVisible, "切回 Mode 3 必须隐藏工艺区域坐标");
            Require(Find<StackPanel>(page, "ItemCoordSection").IsVisible, "切回 Mode 3 必须恢复装备坐标");

            Find<TextBox>(page, "PrimaryInput").Text = "冰霜抗性";
            Descendants(page).OfType<Button>().Single(button => (string?)button.Tag == "primary")
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Find<Slider>(page, "DelaySlider").Value = 77;
            CheckFirstFrameSwitches(window, () => nav.SelectedIndex = 1);
            CheckPageFrame((FrameworkElement)content.Content, window, expectedBody, expectedHeader, expectedTrack);
            var clickerPage = (ClickerPage)content.Content;
            clicker.Hotkey = "Ctrl+F8";
            clicker.HoldHotkey = "Alt+F11";
            clickerPage.RefreshSettingsPresentation();
            Require(Find<TextBlock>(clickerPage, "HotkeyHint").Text.Contains("Ctrl+F8", StringComparison.Ordinal) &&
                    Find<TextBlock>(clickerPage, "HotkeyHint").Text.Contains("Alt+F11", StringComparison.Ordinal) &&
                    Find<TextBlock>(clickerPage, "HotkeyHint").Text.Contains("松开停止", StringComparison.Ordinal),
                    "页头操作提示必须解释按住行为并刷新实际热键");
            Require(panels.All(panel => !FlowingGradient.IsAnimating(panel)), "切走后缓存页面不能继续动画");
            Require(craft.Rules.PrimaryAffixes.Any(rule => rule.Text == "冰霜抗性") && craft.DelayMs == 77, "切页必须收集并保存编辑值");
            var saved = host.Storage.LoadRules()!;
            Require(saved["primary_affixes"]!.AsArray().Any(value =>
                value is JsonValue text && text.GetValue<string>() == "冰霜抗性" ||
                value is JsonObject item && item["text"]?.GetValue<string>() == "冰霜抗性"), "规则文件必须保存新增词缀");
            Snapshot(window, "T11-WPF-Clicker.png");
            for (var index = 2; index < tools.Length; index++)
            {
                CheckFirstFrameSwitches(window, () => nav.SelectedIndex = index);
                Require(content.Content == tools[index].CreatePage(), "工具页面应复用原缓存");
                CheckPageFrame((FrameworkElement)content.Content, window, expectedBody, expectedHeader, expectedTrack);
                if (tools[index] == settings)
                {
                    var settingsPage = (FrameworkElement)content.Content;
                    CheckSettingsSwitches(settingsPage);
                    CheckSettingsPanels(settingsPage, window);
                }
                if (tools[index] == keyLoop)
                {
                    var loopPage = (FrameworkElement)content.Content;
                    UiAuditFixChecks.InvalidDelayEditKeepsPrevious((KeyLoopPage)loopPage, keyLoop, host.Storage);
                    CheckKeyLoopInputMethod(loopPage, keyLoop, host);
                    Find<Button>(loopPage, "MoreButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump();
                    Require(Find<StackPanel>(loopPage, "SlotPanel").Children.Cast<Border>().All(row => row.IsVisible), "加载更多应显示十个槽位");
                    var scroll = Descendants(loopPage).OfType<ScrollViewer>().First();
                    var more = Find<Button>(loopPage, "MoreButton");
                    var loopViewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
                    Require(more.TranslatePoint(new Point(0, more.ActualHeight), loopViewport).Y <= loopViewport.ActualHeight + 1,
                            "默认尺寸展开十槽后，收起按钮仍须完整可见");
                }
                if (content.Content is PotionPage potionPage)
                {
                    Require(host.Storage.LoadSettings()["keyloop"]!["slots"]![1]!["delay_s"]!.GetValue<double>() == 0.16,
                        "切出按键循环页面后仍应保留原精度");
                    CheckPotionPage(window, potionPage, potion, host);
                }
                Snapshot(window, $"T11-WPF-{tools[index].Id}.png");
            }
            CheckFirstFrameSwitches(window, () => nav.SelectedIndex = 0);
            Require(ReferenceEquals(content.Content, page), "切回洗装页应复用同一实例");
            Require(Find<WrapPanel>(page, "PrimaryTags").Children.Count == 3, "切回不能重建或重复添加词缀");
            Require(Find<ItemsControl>(page, "CurrencyGrid").Items.Count == Currency.All.Length, "切回不能重复添加通货");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Pump();
            CheckColumns(page);
            CheckPoolHeaders(page, window);
            foreach (var input in new[] { "PrimaryInput", "SecondaryInput", "ExcludeInput" })
                Require(Find<TextBox>(page, input).ActualWidth >= 100, "最小尺寸下词缀输入框过窄");
            var rulesScroll = Descendants(panels[2]).OfType<ScrollViewer>().First();
            // 增加示例标签确保小窗口溢出；通过实际路由的滚轮事件访问隐藏内容。
            for (var index = 0; index < 8; index++)
            {
                Find<TextBox>(page, "PrimaryInput").Text = $"额外词缀{index}";
                Descendants(page).OfType<Button>().Single(button => (string?)button.Tag == "primary")
                    .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            Pump();
            rulesScroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
            });
            Pump();
            Require(rulesScroll.VerticalOffset > 0, "隐藏滚动条后鼠标滚轮仍须可用");
            rulesScroll.ScrollToBottom(); Pump();
            Require(rulesScroll.VerticalOffset > 0, "最小窗口下规则滚动条必须可用");
            var exclude = Find<TextBox>(page, "ExcludeInput");
            var viewport = Descendants(rulesScroll).OfType<ScrollContentPresenter>().First();
            Require(exclude.TranslatePoint(new Point(0, exclude.ActualHeight), viewport).Y <= viewport.ActualHeight + 1,
                    "滚动到底部后排除词缀输入必须完整可见");
            rulesScroll.ScrollToTop(); Pump();
            Snapshot(window, "T11-WPF-Minimum.png");
            for (var index = 1; index < tools.Length; index++)
            {
                nav.SelectedIndex = index;
                Pump();
                var smallPage = (FrameworkElement)content.Content;
                if (tools[index] == settings)
                {
                    CheckSettingsPanels(smallPage, window);
                    CheckSettingsSwitches(smallPage);
                    var general = Find<Border>(smallPage, "GeneralSettingsPanel");
                    var scroll = Descendants(general).OfType<ScrollViewer>().First();
                    scroll.ScrollToBottom(); Pump();
                    Require(Find<ToggleButton>(smallPage, "KeyLoopNotificationCheck").IsVisible,
                            "最小窗口仍须能滚动访问右栏最后一个开关");
                    Snapshot(window, "T11-WPF-Settings-minimum.png");
                }
                else if (smallPage is PotionPage)
                {
                    CheckHeaderHint(smallPage, window);
                    var scroll = Descendants(smallPage).OfType<ScrollViewer>().First();
                    var potionViewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
                    var lastKey = Find<Button>(smallPage, "Slot5KeyButton");
                    scroll.ScrollToBottom();
                    Pump();
                    Require(lastKey.TranslatePoint(new Point(0, lastKey.ActualHeight), potionViewport).Y <= potionViewport.ActualHeight + 1,
                            "最小尺寸下应能访问第五个药剂槽");
                    Snapshot(window, "T11-WPF-potion-minimum.png");
                }
                else CheckHeaderHint(smallPage, window);
            }
            nav.SelectedIndex = 0; Pump();
            CheckAds(window);
            UiArchitectureChecks.CheckPages(page, craft, (ClickerPage)clicker.CreatePage(), clicker,
                (KeyLoopPage)keyLoop.CreatePage(), keyLoop, host.Storage);
            ArchitectureBoundaryChecks.CheckDeclaredCount(window, registry, host);
            UiPerformanceChecks.CheckPages(window, page, (ClickerPage)clicker.CreatePage(),
                (KeyLoopPage)keyLoop.CreatePage(), settings);
            ReleaseNotesWindowChecks.Check(window);
            FaqChecks.Check(window);
            ReleaseNotesHistoryWindowChecks.Check(window);
            ConfigurationReviewChecks.CheckCraftDelayPage(window);
            CraftMapPageChecks.CheckPages(page, craft, host, window);
            CheckThemePicker(window, host, nav, page, panels);
            window.WindowState = WindowState.Minimized;
            Pump();
            Require(panels.All(panel => !FlowingGradient.IsAnimating(panel)), "最小化后应暂停动画");
            window.WindowState = WindowState.Normal;
            window.Hide();
            Pump();
            Require(panels.All(panel => !FlowingGradient.IsAnimating(panel)), "隐藏后应暂停动画");
        }
        finally
        {
            window?.Close();
            foreach (var tool in tools) tool.OnShutdown();
            host.Hotkeys.UnregisterAll(); host.Sound.Dispose(); host.Notification.Dispose(); host.Network.Dispose();
            foreach (var (path, bytes) in originals)
            {
                if (bytes is null) File.Delete(path);
                else File.WriteAllBytes(path, bytes);
            }
            app.Shutdown();
        }
    }

    private static void CheckFirstFrameSwitches(Window window, Action display)
    {
        var observed = false;
        Exception? failure = null;
        EventHandler? inspect = null;
        inspect = (_, _) =>
        {
            // Rendering 为应用全局事件；忽略其他测试窗口和本窗口尚未显示控件的帧。
            if (!window.IsVisible || !window.IsLoaded) return;
            try
            {
                var switches = Descendants(window).OfType<ToggleButton>()
                    .Where(toggle => toggle.IsVisible && toggle.Template?.FindName("Track", toggle) is Border).ToArray();
                if (switches.Length == 0) return;
                CompositionTarget.Rendering -= inspect;
                observed = true;
                foreach (var toggle in switches) CheckSwitchPose(toggle);
            }
            catch (Exception error) { failure = error; }
        };
        CompositionTarget.Rendering += inspect;
        try { display(); Pump(80); }
        finally { CompositionTarget.Rendering -= inspect; }
        Require(observed, "未观察到切页后的真实渲染帧");
        if (failure is not null) throw new InvalidOperationException("开关首次显示不应补播状态动画", failure);
    }

    private static void CheckSwitchPose(ToggleButton toggle)
    {
        var transform = (TranslateTransform)((System.Windows.Shapes.Ellipse)toggle.Template.FindName("Thumb", toggle)).RenderTransform;
        var track = (Border)toggle.Template.FindName("Track", toggle);
        var checkedTrack = (Border)toggle.Template.FindName("CheckedTrack", toggle);
        var expected = toggle.IsChecked == true ? 19 : 0;
        var expectedOpacity = toggle.IsChecked == true ? 1 : 0;
        Require(track.Background is SolidColorBrush off && off.Color == ((SolidColorBrush)toggle.FindResource("SwitchTrackOff")).Color &&
                checkedTrack.Background is SolidColorBrush on && on.Color == ((SolidColorBrush)toggle.FindResource("AccentBrush")).Color &&
                Math.Abs(transform.X - expected) < .01 && Math.Abs(checkedTrack.Opacity - expectedOpacity) < .01,
            $"首帧应呈现保存开关状态和当前配色：{toggle.Name}/{toggle.Content} X={transform.X:0.000}/{expected}, opacity={checkedTrack.Opacity:0.000}/{expectedOpacity}");
    }

    private static void CheckInteractiveSwitchAnimation()
    {
        var toggle = new ToggleButton { Content = "测试", IsChecked = true, Style = (Style)Application.Current.FindResource("ModernSwitchStyle"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var probe = new Window { Width = 180, Height = 110, ShowActivated = false, ShowInTaskbar = false, Content = toggle };
        try
        {
            CheckFirstFrameSwitches(probe, probe.Show);
            double Offset() => ((TranslateTransform)((System.Windows.Shapes.Ellipse)toggle.Template.FindName("Thumb", toggle)).RenderTransform).X;
            double TrackBlend() => ((Border)toggle.Template.FindName("CheckedTrack", toggle)).Opacity;
            toggle.IsChecked = false;
            Pump(60);
            Require(Offset() is > 0 and < 19 && TrackBlend() is > 0 and < 1,
                $"关闭开关应平滑移动并过渡轨道颜色，位置={Offset():0.000}，轨道={TrackBlend():0.000}");
            Pump(160); CheckSwitchPose(toggle);
            toggle.IsChecked = true;
            Pump(60);
            Require(Offset() is > 0 and < 19 && TrackBlend() is > 0 and < 1,
                $"启用开关应平滑移动并过渡轨道颜色，位置={Offset():0.000}，轨道={TrackBlend():0.000}");
            Pump(160); CheckSwitchPose(toggle);
        }
        finally { probe.Close(); }
    }

    private static void CheckRestoredSpeed(ToolHost current, int expected)
    {
        var saved = current.Storage.LoadSettings();
        Require(saved["host"]?["gradient_speed"]?.GetValue<int>() == expected, "窗口调整速度后应立即写入配置");
        var registry = new ToolRegistry();
        var reopenedHost = new ToolHost(registry);
        var settings = new SettingsTool(new CraftTool(), new ClickerTool(), new KeyLoopTool(), new HideoutTool());
        settings.Initialize(reopenedHost);
        settings.LoadSettings(JsonSerializer.SerializeToElement(saved["host"]));
        var reopened = new MainWindow(registry, reopenedHost) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            reopened.Show(); Pump();
            Require(Find<Slider>(reopened, "GradientSpeed").Value == expected && FlowingGradient.GetSpeed(reopened) == expected,
                    "重新创建窗口必须恢复实际速度绑定，包括停止档");
        }
        finally
        {
            reopened.Close();
            reopenedHost.Hotkeys.UnregisterAll(); reopenedHost.Sound.Dispose(); reopenedHost.Notification.Dispose(); reopenedHost.Network.Dispose();
        }
    }

    private static void CheckCurrencies(CraftPage page, CraftMode mode)
    {
        var visible = Find<ItemsControl>(page, "CurrencyGrid").Items.Cast<Border>().Where(border => border.IsVisible).ToArray();
        Require(visible.Length == Currency.ModeCurrencies[mode].Length, "通货显示子集与当前模式不一致");
        foreach (var card in visible)
            foreach (var button in Descendants(card).OfType<Button>().Where(button => button.IsVisible))
                Require(button.ActualWidth > 18 && button.TranslatePoint(new Point(button.ActualWidth, 0), card).X <= card.ActualWidth + 1,
                        "坐标按钮不能溢出通货卡片");
    }

    private static void CheckCraftSelections(CraftPage page, CraftTool craft, Window window, ToolHost host)
    {
        var controls = Find<StackPanel>(page, "PrimaryHitControls");
        var secondary = Find<StackPanel>(page, "SecondaryPoolSection");
        Find<RadioButton>(page, "Mode2Radio").IsChecked = true;
        Pump();
        Require(controls.IsVisible && secondary.IsVisible, "Mode2 直接显示主次命中与两个池");
        Require(Find<StackPanel>(page, "SecondaryHitControls").IsVisible, "Mode2显示次池旁的命中选择");
        var altAug = Find<RadioButton>(page, "Mode2AltAug");
        var scourAlch = Find<RadioButton>(page, "Mode2ScourAlch");
        Require(scourAlch.IsChecked == true && altAug.IsChecked != true, "应恢复保存的重铸＋点金");
        altAug.IsChecked = true;
        Require(scourAlch.IsChecked != true && !craft.Mode2ScourAlch, "选择改造＋增幅应关闭另一个子模式");
        scourAlch.IsChecked = true;
        Require(altAug.IsChecked != true && craft.Mode2ScourAlch, "选择重铸＋点金应立即同步子模式");
        CheckPoolHeaders(page, window);
        Find<RadioButton>(page, "PrimaryHit3").IsChecked = true;
        Find<RadioButton>(page, "SecondaryHit3").IsChecked = true;
        Require(Find<RadioButton>(page, "PrimaryHit3").IsChecked == true &&
                Find<RadioButton>(page, "SecondaryHit3").IsChecked == true, "编辑超限不得回退选择或弹窗");
        Find<RadioButton>(page, "Mode1Radio").IsChecked = true;
        Pump();
        Require(!controls.IsVisible && !secondary.IsVisible && Find<TextBlock>(page, "SingleHitHint").IsVisible,
                "单通货去掉自定义数量和次池，只显示一命中规则");
        page.CollectRulesFromUi();
        Require(craft.Rules.RequiredPrimaryHits == 1 && craft.Rules.RequiredSecondaryHits == 0 &&
                craft.Rules.PrimaryHitCount == 3 && craft.Rules.SecondaryHitCount == 3,
                "单通货运行固定主1次0，装备共享编辑数量仍为3+3");
        var saved = host.Storage.LoadRules()!;
        Require(saved["primary_hit_count"]!.GetValue<int>() == 1 && saved["secondary_hit_count"]!.GetValue<int>() == 0 &&
                craft.Rules.PrimaryHitCount == 3 && craft.Rules.SecondaryHitCount == 3,
                "单通货保存固定1/0，不回写源装备共享编辑数量");
        Snapshot(window, "T11-WPF-Single-default.png");
        var currencies = new[] { "SingleAlterationRadio", "SingleChaosRadio", "SingleCustomRadio" }
            .Select(name => Find<RadioButton>(page, name)).ToArray();
        foreach (var currency in currencies)
        {
            currency.IsChecked = true;
            Require(currencies.Count(option => option.IsChecked == true) == 1 &&
                    craft.Rules.SingleCurrency == (string)currency.Tag, "通货开关应互斥并立即更新运行规则");
        }
        foreach (var card in Find<ItemsControl>(page, "CurrencyGrid").Items.Cast<Border>().Where(card => card.IsVisible))
        {
            Descendants(card).OfType<TextBlock>().First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Require(craft.Rules.SingleCurrency == Currency.Custom, "坐标卡片名称不能改变使用通货");
        }
        var presets = Find<ComboBox>(page, "PresetCombo");
        PromptChecks.WithResponse(() => presets.SelectedItem = "appearance-check-limit", MessageBoxResult.Yes);
        page.CollectRulesFromUi();
        Require(craft.Rules.RequiredPrimaryHits == 1 && craft.Rules.RequiredSecondaryHits == 0 &&
                craft.Rules.PrimaryHitCount == 3 && craft.Rules.SecondaryHitCount == 3,
                "单通货载入旧3+3预设保留共享数量，判定仍固定一命中");
        var previousTarget = host.Foreground.TargetProcess;
        host.Foreground.TargetProcess = "isolated-test.exe";
        try
        {
            foreach (var (modeName, maximum) in new[] { ("Mode2Radio", 2), ("Mode3Radio", 3) })
            {
                Find<RadioButton>(page, modeName).IsChecked = true; Pump();
                page.CollectRulesFromUi();
                Require(craft.Rules.PrimaryHitCount == 3 && craft.Rules.SecondaryHitCount == 3,
                    "切回多通货应保留旧预设的主次数量");
                var message = PromptChecks.WithResponse(craft.Start, MessageBoxResult.OK,
                    dialog => PromptChecks.Snapshot(dialog, $"Mode{maximum}规则提醒.png"));
                Require(message.Contains($"不能超过 {maximum}", StringComparison.Ordinal), "启动时应显示当前模式的正确上限");
                Require(!host.Statuses.Read(craft.Id).AnyRunning, "超限启动必须在发送输入之前拒绝");
            }
        }
        finally { host.Foreground.TargetProcess = previousTarget; }
        PromptChecks.WithResponse(() => presets.SelectedItem = "appearance-check-baseline", MessageBoxResult.Yes);
        Find<RadioButton>(page, "SingleAlterationRadio").IsChecked = true;
        page.CollectRulesFromUi();
        Require(craft.Rules.Validate().Ok, "Mode3 修正为2+1后应保持原运行规则");
    }

    private static void CheckPoolHeaders(CraftPage page, Window window)
    {
        foreach (var prefix in new[] { "Primary", "Secondary" })
        {
            var header = Find<Grid>(page, prefix + "PoolHeader");
            var controls = Find<StackPanel>(page, prefix + "HitControls");
            var clear = Find<Button>(page, "Clear" + prefix + "Button");
            var label = header.Children.OfType<TextBlock>().Single();
            var labelBounds = Bounds(label, window); var controlsBounds = Bounds(controls, window); var clearBounds = Bounds(clear, window);
            Require(controls.Parent == header && controlsBounds.Left >= labelBounds.Right + 2 && controlsBounds.Right <= clearBounds.Left - 2,
                "命中按钮应在池标题与清空按钮之间，不能重叠");
            Require(Math.Abs(controlsBounds.Top + controlsBounds.Height / 2 - labelBounds.Top - labelBounds.Height / 2) < 1,
                "命中选择必须与词缀池名称同行居中");
        }
    }

    private static void CheckCompactRuleLayout(CraftPage page, CraftTool craft, Window window)
    {
        var original = craft.Rules.CreateSnapshot();
        var scroll = Descendants(Find<Border>(page, "RulesPanel")).OfType<ScrollViewer>().First();
        void SetPool(string prefix, IEnumerable<string> texts)
        {
            Find<Button>(page, "Clear" + prefix + "Button").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            foreach (var text in texts)
            {
                Find<TextBox>(page, prefix + "Input").Text = text;
                Descendants(page).OfType<Button>().Single(button => (string?)button.Tag == prefix.ToLowerInvariant())
                    .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
        }
        try
        {
            SetPool("Primary", ["无情", "独裁", "迸出", "晶化", "汽化", "焦化", "基础物理", "基础冰", "基础火", "基础闪", "基础混沌"]);
            SetPool("Secondary", ["暴击几率", "暴击伤害", "攻击速度", "火焰抗性", "冰霜抗性", "闪电抗性", "混沌抗性"]);
            SetPool("Exclude", []);
            Pump(); CheckPoolHeaders(page, window);
            Console.WriteLine($"INFO 常用11主+7次: extent={scroll.ExtentHeight:0.0}, viewport={scroll.ViewportHeight:0.0}, overflow={scroll.ScrollableHeight:0.0}");
            Require(scroll.ScrollableHeight < 1, "默认窗口的常用词缀数量不应触发滚动");
            Snapshot(window, "T11-WPF-Compact-rules.png");
        }
        finally
        {
            SetPool("Primary", original.PrimaryAffixes.Select(rule => rule.Text));
            SetPool("Secondary", original.SecondaryAffixes.Select(rule => rule.Text));
            SetPool("Exclude", original.ExcludeAffixes.Select(rule => rule.Text));
            page.CollectRulesFromUi(); Pump();
        }
    }

    private static void CheckColumns(CraftPage page)
    {
        var panels = new[] { "ModePanel", "CurrencyPanel", "RulesPanel" }.Select(name => Find<Border>(page, name)).ToArray();
        Require(panels.All(panel => panel.ActualWidth > 250), "三栏可用宽度不足");
        Require(panels.Max(panel => panel.ActualWidth) - panels.Min(panel => panel.ActualWidth) < 2, "三栏应等宽");
        Require(panels[0].TranslatePoint(new Point(), page).Y == panels[2].TranslatePoint(new Point(), page).Y, "三栏顶部应对齐");
    }

    private static Rect Bounds(FrameworkElement element, Window window)
        => new(element.TranslatePoint(new Point(), window), new Size(element.ActualWidth, element.ActualHeight));

    private static void CheckModeOptionsLayout(CraftPage page, Window window)
    {
        var panel = Find<Border>(page, "ModePanel");
        var scroll = Descendants(panel).OfType<ScrollViewer>().Single();
        var delay = Find<Slider>(page, "DelaySlider");
        var options = new (string Mode, string[] Switches)[]
        {
            ("Mode1Radio", ["SingleAlterationRadio", "SingleChaosRadio", "SingleCustomRadio"]),
            ("Mode2Radio", ["Mode2AltAug", "Mode2ScourAlch"]),
            ("Mode3Radio", ["ExaltCheck"]),
            ("Mode4Radio", []),
            ("Mode5Radio", ["MapAlchRadio", "MapChaosRadio", "MapExaltCheck"]),
        };
        var selected = options.Select(entry => Find<RadioButton>(page, entry.Mode)).Single(mode => mode.IsChecked == true);
        var originalSize = new Size(window.Width, window.Height);
        try
        {
            foreach (var size in new[] { originalSize, new Size(window.MinWidth, window.MinHeight) })
            {
                window.Width = size.Width;
                window.Height = size.Height;
                Pump();
                var delayBounds = Bounds(delay, window);
                foreach (var (mode, switches) in options)
                {
                    Find<RadioButton>(page, mode).IsChecked = true;
                    window.UpdateLayout();
                    Require(Bounds(delay, window) == delayBounds && delay.IsVisible &&
                            delayBounds.Top >= Bounds(scroll, window).Bottom && delayBounds.Bottom <= Bounds(panel, window).Bottom,
                            "五种模式均应把延迟固定在工作模式栏的滚动区下方");
                    foreach (var name in switches)
                    {
                        var button = Find<ToggleButton>(page, name);
                        var track = (Border)button.Template.FindName("Track", button);
                        var label = (ContentPresenter)button.Template.FindName("SwitchLabel", button);
                        Require(Bounds(track, window).Right < Bounds(label, window).Left,
                            $"模式选项的开关应位于文字前面 {name}");
                    }
                    if (size == originalSize && mode == "Mode2Radio") Snapshot(window, "T11-WPF-Mode2.png");
                    if (size == originalSize && mode == "Mode4Radio") Snapshot(window, "T11-WPF-Mode4.png");
                }
                Find<RadioButton>(page, "Mode1Radio").IsChecked = true;
                window.UpdateLayout();
                scroll.ScrollToEnd();
                window.UpdateLayout();
                Require(Bounds(delay, window) == delayBounds, "滚动模式选项时延迟滑条应保持原位");
                if (size != originalSize) Snapshot(window, "T11-WPF-Single-compact.png");
                scroll.ScrollToTop();
            }
        }
        finally
        {
            selected.IsChecked = true;
            window.Width = originalSize.Width;
            window.Height = originalSize.Height;
            Pump();
        }
    }

    private static void CheckNavigationSelectionDoesNotChangeMeasure(Window window, ListBox navigation)
    {
        window.UpdateLayout();
        var root = (Grid)window.Content;
        var navPanel = root.Children.OfType<Border>().Single(border => Grid.GetRow(border) == 0);
        var firstItem = navigation.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem
            ?? throw new InvalidOperationException("首个导航容器尚未生成");
        var surface = firstItem.Template.FindName("Surface", firstItem) as Border
            ?? throw new InvalidOperationException("导航项缺少可见边框");
        Require(surface.BorderThickness == new Thickness(1), "导航焦点边框必须预留固定占位");
        CheckTemplateStatesDoNotChangeMeasure(firstItem.Template, "导航项");

        var choiceStyle = (Style)Application.Current.FindResource("ChoiceButtonStyle");
        CheckStyleStatesDoNotChangeMeasure(choiceStyle, "选项单选按钮");
        var comboItemStyle = (Style)Application.Current.FindResource(typeof(ComboBoxItem));
        CheckStyleStatesDoNotChangeMeasure(comboItemStyle, "下拉选项");

        var windowSize = new Size(window.ActualWidth, window.ActualHeight);
        var navHeight = navPanel.ActualHeight;
        var selectedItemSize = new Size(firstItem.ActualWidth, firstItem.ActualHeight);
        navigation.SelectedIndex = 1;
        Pump();
        window.UpdateLayout();
        Require(new Size(window.ActualWidth, window.ActualHeight) == windowSize,
            "切换导航选中态不得改变窗口尺寸");
        Require(Math.Abs(navPanel.ActualHeight - navHeight) < .5,
            "切换导航选中态不得改变自适应顶部栏高度");
        navigation.SelectedIndex = 0;
        Pump();
        window.UpdateLayout();
        Require(Math.Abs(firstItem.ActualWidth - selectedItemSize.Width) < .5 &&
                Math.Abs(firstItem.ActualHeight - selectedItemSize.Height) < .5,
            "导航项选中与未选中不得改变其测量尺寸");
        navigation.SelectedIndex = 0;
    }

    private static void CheckStyleStatesDoNotChangeMeasure(Style style, string name)
    {
        var template = style.Setters.OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value as ControlTemplate
            ?? throw new InvalidOperationException($"{name} 缺少控件模板");
        CheckTemplateStatesDoNotChangeMeasure(template, name);
    }

    private static void CheckTemplateStatesDoNotChangeMeasure(ControlTemplate template, string name)
    {
        string[] measureProperties = ["Width", "Height", "MinWidth", "MinHeight", "Margin", "Padding",
            "BorderThickness", "FontSize", "FontWeight", "LayoutTransform"];
        foreach (var trigger in template.Triggers.OfType<Trigger>())
        {
            var change = trigger.Setters.OfType<Setter>().FirstOrDefault(setter => measureProperties.Contains(setter.Property.Name,
                StringComparer.Ordinal));
            Require(change is null,
                $"{name} 的 {trigger.Property.Name} 状态不能动态修改 {change?.Property.Name}");
        }
    }

    private static void CheckPageFrame(FrameworkElement page, Window window, Rect expectedBody, Rect expectedHeader, Rect expectedTrack)
    {
        var body = Bounds(Find<FrameworkElement>(page, "PageBody"), window);
        var header = Bounds(Find<Grid>(page, "PageHeader"), window);
        Require(Math.Abs(body.X - expectedBody.X) < 1 && Math.Abs(body.Y - expectedBody.Y) < 1 &&
                Math.Abs(body.Width - expectedBody.Width) < 1 && Math.Abs(body.Height - expectedBody.Height) < 1,
                "切换工具时内容区域的位置、宽高必须一致");
        Require(header == expectedHeader, "页面标题区域必须一致");
        Require(Descendants(page).OfType<ScrollBar>().All(bar => bar.Orientation != Orientation.Vertical || !bar.IsVisible),
                "页面不能显示右侧滚动条");
        var enable = page.FindName("EnableToolSwitch") as ToggleButton ?? page.FindName("EnableCheck") as ToggleButton;
        if (enable is null) return; // 设置页不提供工具启用开关。
        var track = Bounds((Border)enable.Template.FindName("Track", enable), window);
        Require(Math.Abs(track.Right - expectedTrack.Right) < 1 && Math.Abs(track.Y - expectedTrack.Y) < 1,
                "各工具的启用开关必须对齐到同一位置");
        CheckHeaderHint(page, window);
    }

    private static void CheckPotionPage(Window window, PotionPage page, PotionTool tool, ToolHost host)
    {
        var body = Find<Border>(page, "PageBody");
        var hint = Find<TextBlock>(page, "CaptureHint");
        var hotkeyHint = Find<TextBlock>(page, "HotkeyHint");
        Require(hotkeyHint.Text == "F10 触发已启用的药剂槽", "首次显示应提示默认触发键及用途");

        IEditableHotkeyProvider hotkeys = tool;
        var binding = hotkeys.GetEditableHotkeys().Single();
        binding.Apply("Mouse4");
        hotkeys.RefreshSettingsPresentation();
        Require(hotkeyHint.Text == "鼠标4 触发已启用的药剂槽", "修改后应显示当前触发键的可读名称");
        binding.Apply(string.Empty);
        hotkeys.RefreshSettingsPresentation();
        Require(hotkeyHint.Text == "尚未设置快捷键", "清空触发键后应提示未绑定");
        binding.Apply(binding.DefaultKey);
        hotkeys.RefreshSettingsPresentation();

        Require(hint.Visibility == Visibility.Collapsed && !Descendants(body).OfType<TextBlock>().Any(text =>
                    text.Text.Contains("30 ms", StringComparison.Ordinal) || text.Text.Contains("点击可录制", StringComparison.Ordinal)),
                "闲时页脚与槽位上方不应显示说明");
        var switches = Descendants(body).OfType<ToggleButton>().ToArray();
        var keys = Descendants(body).OfType<Button>().ToArray();
        var switchStyle = page.FindResource("ModernSwitchStyle");
        Require(switches.Length == PotionTool.SlotCount && switches.All(slot => ReferenceEquals(slot.Style, switchStyle)) &&
                keys.Length == PotionTool.SlotCount, "每个药剂槽只应提供一个统一滑块和一个按键按钮");

        foreach (var slot in switches) slot.IsChecked = false;
        var saved = host.Storage.LoadSettings()[tool.Id]!["slots"]!.AsArray();
        Require(tool.IsEnabled && saved.Count == PotionTool.SlotCount, "总开关打开时也可以关闭所有槽位");
        for (var index = 0; index < PotionTool.SlotCount; index++)
        {
            var key = (index + 1).ToString();
            Require(!tool.IsSlotEnabled(index) && saved[index]!["enabled"]!.GetValue<bool>() == false &&
                    saved[index]!["key"]!.GetValue<string>() == key && (string?)keys[index].Content == key,
                    "关闭槽位必须保存开关，且保留已有键位");
        }
        foreach (var slot in switches) slot.IsChecked = true;
        Require(Enumerable.Range(0, PotionTool.SlotCount).All(tool.IsSlotEnabled), "槽位应能用原键位重新开启");

        var inputMethodWasEnabled = InputMethod.GetIsInputMethodEnabled(keys[0]);
        var registrations = 0;
        host.Hotkeys.RegistrationOverride = _ => { registrations++; return []; };
        try
        {
            keys[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(hint.IsVisible && hint.Text.Contains("全局热键已暂停", StringComparison.Ordinal) &&
                    !InputMethod.GetIsInputMethodEnabled(keys[0]) && !switches[0].IsEnabled,
                    "录制期间应显示暂停提示并抑制输入法");
            keys[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(registrations == 1 && hint.Visibility == Visibility.Collapsed &&
                    InputMethod.GetIsInputMethodEnabled(keys[0]) == inputMethodWasEnabled && tool.SlotKey(0) == "1",
                    "再次点击录制按钮应取消，恢复热键和输入法并保留原键位");

            keys[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Find<ListBox>(window, "ToolList").Focus();
            Require(registrations == 2 && hint.Visibility == Visibility.Collapsed,
                    "焦点离开页面时应结束录制并恢复热键");

            keys[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var source = PresentationSource.FromVisual(keys[0])!;
            keys[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            Require(registrations == 3 && hint.Visibility == Visibility.Collapsed && tool.SlotKey(0) == "1",
                    "Esc 应恢复热键并保留原键位");

            keys[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            keys[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Oem3)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            var savedKey = host.Storage.LoadSettings()[tool.Id]!["slots"]![0]!["key"]!.GetValue<string>();
            Require(registrations == 4 && hint.Visibility == Visibility.Collapsed && tool.SlotKey(0) == "Oem3" && savedKey == "Oem3",
                    "录制成功应保存新键位并恢复热键");
            tool.SetSlotKey(0, "1");
            page.RefreshEnabledPresentation();
        }
        finally
        {
            page.CancelCapture(interactive: false);
            host.Hotkeys.RegistrationOverride = null;
        }
    }

    private static void CheckKeyLoopInputMethod(FrameworkElement page, KeyLoopTool tool, ToolHost host)
    {
        var slot = (Grid)((Border)Find<StackPanel>(page, "SlotPanel").Children[0]).Child;
        var key = slot.Children.OfType<Button>().First();
        var wasEnabled = InputMethod.GetIsInputMethodEnabled(key);
        var registrations = 0;
        host.Hotkeys.RegistrationOverride = _ => { registrations++; return []; };
        try
        {
            key.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(tool.HotkeysPausedForCapture && !InputMethod.GetIsInputMethodEnabled(key),
                "按键循环录制应和药剂槽一样暂停热键和输入法");
            key.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(key)!,
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require(registrations == 1 && !tool.HotkeysPausedForCapture &&
                    InputMethod.GetIsInputMethodEnabled(key) == wasEnabled,
                "Esc 应同时恢复热键和原输入法状态");
        }
        finally
        {
            tool.EndSlotCapture(notify: false);
            host.Hotkeys.RegistrationOverride = null;
        }
    }

    private static void CheckHeaderHint(FrameworkElement page, Window window)
    {
        var header = Find<Grid>(page, "PageHeader");
        var hint = header.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 1);
        var title = header.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 0);
        var enable = header.Children.OfType<ToggleButton>().Single();
        var hintBounds = Bounds(hint, window);
        Require(hint.IsVisible && hint.FontSize >= 14 && hint.Opacity == 1 && hint.Text.Length > 0,
                "操作提示必须放大并保持可见");
        Require(hintBounds.Left > Bounds(title, window).Right && hintBounds.Right < Bounds(enable, window).Left &&
                hintBounds.Top >= Bounds(header, window).Top && hintBounds.Bottom <= Bounds(header, window).Bottom + 1,
                "操作提示须位于标题和开关中间，不能溢出页头");
    }

    private static void CheckSettingsPanels(FrameworkElement page, Window window)
    {
        var left = Bounds(Find<Border>(page, "HotkeyPanel"), window);
        var right = Bounds(Find<Border>(page, "GeneralSettingsPanel"), window);
        Require(Math.Abs(left.Width - right.Width) < 1 && Math.Abs(left.Height - right.Height) < 1 &&
                Math.Abs(left.Top - right.Top) < 1 && Math.Abs(left.Bottom - right.Bottom) < 1,
                "设置左右两个模块须等宽、等高且上下对齐");
        Require(Find<Grid>(page, "PageBody").Children.OfType<Border>().Count() == 2,
                "设置页面只应存在两块主要模块");
    }

    private static void CheckSettingsSwitches(FrameworkElement page)
    {
        var switches = new[] { "AutoDetectCheck", "CraftSoundCheck", "CraftPopupCheck", "ClickerNotificationCheck", "KeyLoopNotificationCheck" }
            .Select(name => Find<ToggleButton>(page, name)).ToArray();
        var rightEdges = switches.Select(toggle =>
        {
            var track = (Border)toggle.Template.FindName("Track", toggle);
            return track.TranslatePoint(new Point(track.ActualWidth, 0), page).X;
        }).ToArray();
        Require(rightEdges.Max() - rightEdges.Min() < 1, "设置中的全部开关必须在行尾对齐");
    }

    private static byte[] BackgroundPixels(Border panel)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        // 左侧空白带避开卡片和文字，采样当前渐变的有色区域。
        var pixels = new byte[8 * 20 * 4];
        bitmap.CopyPixels(new Int32Rect(5, (int)(panel.ActualHeight * .45), 8, 20), pixels, 8 * 4, 0);
        return pixels;
    }

    private static void CheckSwitchHitArea(ToggleButton toggle)
    {
        var track = (Border)toggle.Template.FindName("Track", toggle);
        var trackCenter = track.TranslatePoint(new Point(track.ActualWidth / 2, track.ActualHeight / 2), toggle);
        Require(toggle.InputHitTest(trackCenter) is not null, "开关轨道必须可点击");
        Require(toggle.InputHitTest(new Point(2, toggle.ActualHeight / 2)) is null, "标签不能扩大开关点击范围");
    }

    private static void CheckAds(MainWindow window)
    {
        var legacy = new AdItem { Location = "top", Type = "text", Text = "旧文字广告" };
        var styled = new AdItem
        {
            Location = "top", Type = "text", Text = "文字样式",
            TextStyle = new AdTextStyle("Segoe UI", 18, 0xBE7224, true, true, true),
        };
        var banner = new AdItem
        {
            Location = "bottom", Type = "text", Text = "图片回退", ImageAlt = "图片说明",
            ImageUrl = new Uri("https://open.cancanneed.top/ads/banner.png"), Link = "https://example.com/promo",
        };
        var hidden = new AdItem { Location = "bottom", Type = "text", Text = "下一条", ImageUrl = banner.ImageUrl };
        var requests = window.ApplyAds([legacy, styled, banner, hidden]);
        Pump();
        var strip = Find<Border>(window, "AdBanner");
        var stripHeight = strip.ActualHeight;
        var panel = Find<StackPanel>(window, "TopAdPanel");
        var right = Find<Button>(window, "BottomAdButton");
        Require(panel.Children.Count == 2 && right.IsVisible && requests.SequenceEqual([banner]) &&
                right.Content is TextBlock { Text: "图片回退" }, "先显示旧文字和回退文本，只请求可见的首条 bottom 图片");

        var text = (TextBlock)((Button)panel.Children[1]).Content;
        Require(text.FontFamily.Source == "Segoe UI" && text.FontSize == 18 && text.FontWeight == FontWeights.Bold &&
                text.FontStyle == FontStyles.Italic && text.TextDecorations == TextDecorations.Underline &&
                text.Foreground is SolidColorBrush brush && brush.Color == Color.FromRgb(0xBE, 0x72, 0x24),
            "字体、颜色、加粗、斜体和下划线应应用到文字");

        var source = BitmapSource.Create(600, 150, 96, 96, PixelFormats.Gray8, null, new byte[600 * 150], 600);
        window.ApplyAdImage(banner, source);
        Pump();
        Require(right.Content is Image image && image.Source == source && image.Stretch == Stretch.Uniform &&
                image.ActualHeight > 0 && image.ActualHeight <= 36 && right.ActualWidth <= 300 &&
                Equals(right.ToolTip, "图片说明") && Equals(right.Tag, banner.Link) && strip.ActualHeight == stripHeight,
            "最小窗宽下应等比显示图片，保留说明和链接");
    }

    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement
        => root.FindName(name) as T ?? throw new InvalidOperationException($"缺少控件 {name}");

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Pump(int milliseconds = 60)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    internal static void Snapshot(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("SHIKE_UI_PREVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        Pump(160); // 导出时让开关的短动画结束，避免把过渡态当作选中状态。
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * 1.5), (int)Math.Ceiling(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name.Replace("T11-WPF", "T11-v40", StringComparison.Ordinal)));
        encoder.Save(stream);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
