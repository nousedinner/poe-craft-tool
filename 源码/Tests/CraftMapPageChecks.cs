using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShiKe.Host;
using ShiKe.Tools.Craft;

// 复用 AppearanceChecks 的 Application 和真实主窗口；仅触发控件事件，不启动输入任务。
internal static class CraftMapPageChecks
{
    public static void CheckPages(CraftPage page, CraftTool tool, ToolHost host, Window window)
    {
        var rulesPath = Path.Combine(host.Storage.DataDir, "rules.json");
        var beforeRules = File.ReadAllBytes(rulesPath);
        var beforeSettings = File.ReadAllBytes(Path.Combine(host.Storage.DataDir, "settings.json"));
        var presetName = "b2-map-" + Guid.NewGuid().ToString("N");
        var legacyName = presetName + "-legacy";
        try
        {
            Case("第五模式、策略与崇高开关双向同步", () =>
            {
                Radio(page, "Mode5Radio");
                Require(tool.Rules.Mode == CraftMode.Map && tool.Rules.Map.Groups.Count == 1,
                    "选择第五模式须即时创建地图目标组");
                foreach (var name in new[] { "Mode5Frame", "GoalGroupTabs", "GoalGroupHint", "GoalGroupButtons", "MapPropertySection", "ItemCoordSection" })
                    Require(Find<FrameworkElement>(page, name).Visibility == Visibility.Visible, name + " 应显示");
                foreach (var name in new[] { "Mode2Frame", "Mode3Frame", "SingleCurrencyFrame", "HarvestAreaSection", "HarvestBenchSection" })
                    Require(Find<FrameworkElement>(page, name).Visibility == Visibility.Collapsed, name + " 应隐藏");
                Require(Find<RadioButton>(page, "MapAlchRadio").IsChecked == true, "默认点金策略");
                Radio(page, "MapChaosRadio");
                Require(tool.Rules.Map.Strategy == MapStrategy.ChaosExalt, "混沌策略即时同步");
                Radio(page, "MapAlchRadio");
                Require(tool.Rules.Map.Strategy == MapStrategy.AlchScourExalt, "可恢复点金策略");
                var mapExalt = Find<ToggleButton>(page, "MapExaltCheck");
                var equipmentExalt = Find<ToggleButton>(page, "ExaltCheck");
                foreach (var enabled in new[] { false, true })
                {
                    mapExalt.IsChecked = enabled;
                    Require(tool.UseExalt == enabled && equipmentExalt.IsChecked == enabled, "地图开关即时同步装备开关");
                    Radio(page, "Mode3Radio");
                    Require(tool.UseExalt == enabled && equipmentExalt.IsChecked == enabled, "地图切到装备保持崇高选择");
                    Radio(page, "Mode5Radio");
                    Require(tool.UseExalt == enabled && mapExalt.IsChecked == enabled, "切回地图不覆盖崇高选择");
                }
                Radio(page, "Mode3Radio");
                foreach (var enabled in new[] { false, true })
                {
                    equipmentExalt.IsChecked = enabled;
                    Require(tool.UseExalt == enabled && mapExalt.IsChecked == enabled, "装备开关即时同步地图开关");
                    Radio(page, "Mode5Radio");
                    Require(tool.UseExalt == enabled && mapExalt.IsChecked == enabled, "装备切到地图保持崇高选择");
                    Radio(page, "Mode3Radio");
                }
                Radio(page, "Mode5Radio");
            });

            Case("默认窗口地图选项直接可见且两列不横溢", () =>
            {
                var originalSize = new Size(window.Width, window.Height);
                try
                {
                    window.Width = 1100; window.Height = 800;
                    var modeScroll = Descendants(Find<Border>(page, "ModePanel")).OfType<ScrollViewer>().Single();
                    modeScroll.ScrollToTop(); Pump();
                    AppearanceChecks.Snapshot(window, "B2-map-default.png");
                    CheckMapOptions(page, modeScroll);
                    Require(Find<StackPanel>(page, "GoalGroupButtons").Children.OfType<TextBlock>().Count() == 0 &&
                            Find<TextBlock>(page, "GoalGroupHint").Text == "任一组满足即可（组外 OR）" &&
                            Find<TextBlock>(page, "GoalGroupHint").IsVisible, "组外OR说明单独显示，按钮行只保留组操作");
                }
                finally
                {
                    window.Width = originalSize.Width; window.Height = originalSize.Height;
                    Pump();
                }
            });

            Case("目标组切换隔离词缀、数量、属性及全局排除", () =>
            {
                foreach (var pool in new[] { "Primary", "Secondary", "Exclude" }) Click(page, "Clear" + pool + "Button");
                Affix(page, "Primary", "地图主词缀一");
                Affix(page, "Secondary", "共享次词缀");
                Affix(page, "Exclude", "全局排除");
                Radio(page, "PrimaryHit1"); Radio(page, "SecondaryHit1");
                Property(page, "more_currency", "90", "");
                Click(page, "AddGoalGroupButton");
                Require(tool.Rules.Map.Groups.Count == 2 && Tags(page, "PrimaryTags").Length == 0 &&
                        Tags(page, "SecondaryTags").Length == 0 && PropertyChips(page).Length == 0 &&
                        Find<RadioButton>(page, "PrimaryHit0").IsChecked == true &&
                        Find<RadioButton>(page, "SecondaryHit0").IsChecked == true, "新增空组并切过去");
                Affix(page, "Primary", "地图主词缀二");
                Affix(page, "Primary", "地图主词缀三");
                Affix(page, "Secondary", "共享次词缀");
                Radio(page, "PrimaryHit2"); Radio(page, "SecondaryHit1");
                Property(page, "rarity", "90", "140");
                Require(tool.Rules.Map.Groups[0].PrimaryAffixes.Single().Text == "地图主词缀一" &&
                        tool.Rules.Map.Groups[0].Properties.Single().Key == "more_currency" &&
                        tool.Rules.Map.Groups[1].PrimaryAffixes.Count == 2 &&
                        tool.Rules.Map.Groups[1].Properties.Single().Key == "rarity", "组2编辑不能覆盖组1");
                SelectGroup(page, 0);
                Require(Tags(page, "PrimaryTags").SequenceEqual(["地图主词缀一"]) &&
                        PropertyChips(page).Single().Content as string == "更多通货 ≥ 90" &&
                        Find<RadioButton>(page, "PrimaryHit1").IsChecked == true, "组1编辑器恢复");
                SelectGroup(page, 1);
                Require(Tags(page, "PrimaryTags").SequenceEqual(["地图主词缀二", "地图主词缀三"]) &&
                        PropertyChips(page).Single().Content as string == "物品稀有度 90～140" &&
                        Find<RadioButton>(page, "PrimaryHit2").IsChecked == true &&
                        Tags(page, "ExcludeTags").SequenceEqual(["全局排除"]) &&
                        tool.Rules.ExcludeAffixes.Single().Text == "全局排除", "组2及全局排除恢复");
                Click(page, "ClearPrimaryButton");
                Require(tool.Rules.Map.Groups[1].PrimaryAffixes.Count == 0 &&
                        tool.Rules.Map.Groups[0].PrimaryAffixes.Count == 1, "清空只作用当前组");
                Affix(page, "Primary", "地图主词缀二"); Affix(page, "Primary", "地图主词缀三");
                var lastTag = (StackPanel)((Border)Find<WrapPanel>(page, "PrimaryTags").Children[^1]).Child;
                lastTag.Children.OfType<TextBlock>().Last().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                Require(tool.Rules.Map.Groups[1].PrimaryAffixes.Count == 1 &&
                        tool.Rules.Map.Groups[0].PrimaryAffixes.Count == 1, "删除词缀只作用当前组");
                Radio(page, "PrimaryHit1");
                var selected = Find<WrapPanel>(page, "GoalGroupTabs").Children.OfType<Button>().ToArray();
                Require(selected.Select(button => (string)button.Content).SequenceEqual(["组1", "组2"]) &&
                        ReferenceEquals(selected[1].BorderBrush, page.FindResource("AccentBrush")), "tabs 编号与选中强调色");
            });

            Case("六种地图属性、空边界、数值精度与chip删除", () =>
            {
                var labels = new[] { "异界掉落", "物品稀有度", "怪物群大小", "更多通货", "更多地图", "更多丝线" };
                var keys = new[] { "quantity", "rarity", "pack_size", "more_currency", "more_maps", "more_silk" };
                Require(Find<ComboBox>(page, "MapPropertyKey").Items.Cast<ComboBoxItem>().Select(item => (string)item.Content)
                    .SequenceEqual(labels), "六项使用游戏原文");
                for (var index = 0; index < keys.Length; index++)
                {
                    Property(page, keys[index], "30.25", "40.5");
                    var property = tool.Rules.Map.Groups[1].Properties[^1];
                    Require(property.Key == keys[index] && property.Min == 30.25m && property.Max == 40.5m &&
                            PropertyChips(page)[^1].Content as string == labels[index] + " 30.25～40.5", "属性键/数值与chip一致");
                    var count = tool.Rules.Map.Groups[1].Properties.Count;
                    Click(PropertyChips(page)[^1]);
                    Require(tool.Rules.Map.Groups[1].Properties.Count == count - 1 &&
                            tool.Rules.Map.Groups[0].Properties.Count == 1, "点击属性chip仅删除当前组条件");
                }
                Property(page, "pack_size", "", "50");
                Require(tool.Rules.Map.Groups[1].Properties[^1].Min == decimal.MinValue &&
                        PropertyChips(page)[^1].Content as string == "怪物群大小 ≤ 50", "空下限表达不限");
                var minJson = CraftPreset.FromRules(tool.Rules).ToJson()["goal_groups"]![1]!["properties"]!.AsArray()[^1]!.AsObject();
                Require(minJson.ContainsKey("min") && minJson["min"] is null, "空下限写为JSON null");
                Property(page, "more_silk", "20", "20");
                Require(tool.Rules.Map.Groups[1].Properties[^1].Max == 20, "相等上下限合法");
            });

            Case("非法属性与键盘粘贴校验不污染规则", () =>
            {
                var before = CraftPreset.FromRules(tool.Rules).ToJson();
                var beforeCount = PropertyChips(page).Length;
                foreach (var (min, max, error) in new[] { ("", "", "请至少填写下限或上限。"), ("  ", "\t", "请至少填写下限或上限。"),
                    ("140", "90", "下限"), ("abc", "", "数字"),
                    ("", "NaN", "数字"), ("1e3", "", "数字"), ("79228162514264337593543950336", "", "数字") })
                {
                    Property(page, "quantity", min, max);
                    Require(Find<TextBlock>(page, "CraftExceptionText").Text.Contains(error, StringComparison.Ordinal) &&
                            PropertyChips(page).Length == beforeCount &&
                            JsonNode.DeepEquals(before, CraftPreset.FromRules(tool.Rules).ToJson()), "非法输入须提示且规则不变");
                }
                Find<ComboBox>(page, "MapPropertyKey").SelectedIndex = -1;
                Click(page, "AddMapPropertyButton");
                Require(Find<TextBlock>(page, "CraftExceptionText").Text.Contains("有效", StringComparison.Ordinal) &&
                        JsonNode.DeepEquals(before, CraftPreset.FromRules(tool.Rules).ToJson()), "未知属性拒绝");
                var input = Find<TextBox>(page, "MapPropertyMin");
                input.Clear();
                var composition = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, input, "abc"))
                    { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                input.RaiseEvent(composition);
                Require(composition.Handled, "键盘非数字在输入时拒绝");
                var paste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "abc"), false, DataFormats.UnicodeText)
                    { RoutedEvent = DataObject.PastingEvent };
                input.RaiseEvent(paste);
                Require(paste.CommandCancelled, "粘贴非数字拒绝");
                var validPaste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "90.5"), false, DataFormats.UnicodeText)
                    { RoutedEvent = DataObject.PastingEvent };
                input.RaiseEvent(validPaste);
                Require(!validPaste.CommandCancelled, "合法小数可以粘贴");
                Property(page, "quantity", "40", "");
                Require(Find<TextBlock>(page, "CraftExceptionText").Text.Length == 0, "添加成功清除属性错误提示");
                Require(File.ReadAllBytes(rulesPath).SequenceEqual(beforeRules) &&
                        File.ReadAllBytes(Path.Combine(host.Storage.DataDir, "settings.json")).SequenceEqual(beforeSettings),
                    "即时编辑不能提前写盘");
            });

            Case("地图多组、策略、属性及崇高存档和预设往返", () =>
            {
                Radio(page, "MapChaosRadio");
                tool.SaveRulesToStorage();
                tool.SaveEditedState();
                tool.SavePreset(presetName);
                host.Storage.SavePreset(legacyName, new JsonObject { ["primary_affixes"] = new JsonArray("旧装备主词缀"),
                    ["primary_hit_count"] = 1, ["secondary_hit_count"] = 0 });
                var expected = CraftPreset.FromRules(tool.Rules).ToJson();
                Require(host.Storage.LoadRules()!["mode"]!.GetValue<int>() == 5 &&
                        JsonNode.DeepEquals(expected, host.Storage.LoadPreset(presetName)), "保存地图模式和完整预设");
                var reloaded = new CraftTool();
                Window? restoredWindow = null;
                try
                {
                    reloaded.Initialize(host);
                    reloaded.LoadSettings(JsonSerializer.SerializeToElement(host.Storage.LoadSettings()["craft"]));
                    var restored = (CraftPage)reloaded.CreatePage();
                    var disk = File.ReadAllBytes(rulesPath);
                    restored.CollectRulesFromUi();
                    Require(!restored.IsLoaded && File.ReadAllBytes(rulesPath).SequenceEqual(disk), "地图首帧前不覆盖规则");
                    restoredWindow = new Window { Content = restored, Width = 930, Height = 620, ShowActivated = false, ShowInTaskbar = false };
                    restoredWindow.Show(); Pump();
                    Require(Find<RadioButton>(restored, "Mode5Radio").IsChecked == true &&
                            Find<RadioButton>(restored, "MapChaosRadio").IsChecked == true &&
                            Find<ToggleButton>(restored, "MapExaltCheck").IsChecked == true &&
                            Find<ToggleButton>(restored, "ExaltCheck").IsChecked == true &&
                            JsonNode.DeepEquals(expected, CraftPreset.FromRules(reloaded.Rules).ToJson()) &&
                            PropertyChips(restored).Single().Content as string == "更多通货 ≥ 90", "地图加载恢复第1组、策略及崇高");
                    // 干净页面通过真实 ComboBox 选择事件加载；不绕过未保存确认。
                    Find<ComboBox>(restored, "PresetCombo").SelectedItem = legacyName;
                    Require(reloaded.Rules.Map.Groups.Count == 1 && reloaded.Rules.Map.Groups[0].Properties.Count == 0 &&
                            Find<RadioButton>(restored, "MapAlchRadio").IsChecked == true, "地图可载入旧预设并回退点金策略");
                    Find<ComboBox>(restored, "PresetCombo").SelectedItem = presetName;
                    Require(JsonNode.DeepEquals(expected, CraftPreset.FromRules(reloaded.Rules).ToJson()) &&
                            Find<WrapPanel>(restored, "GoalGroupTabs").Children.Count == 2 &&
                            Find<RadioButton>(restored, "MapChaosRadio").IsChecked == true, "地图预设恢复全部组和策略");
                    SelectGroup(restored, 1);
                    Require(PropertyChips(restored).Any(chip => (string)chip.Content == "怪物群大小 ≤ 50") &&
                            reloaded.Rules.Map.Groups[1].Properties.Single(property => property.Key == "pack_size").Min == decimal.MinValue,
                        "空下限经存储恢复且chip不显示存储占位数字");
                    restoredWindow.Content = null; Pump();
                    restoredWindow.Content = restored; Pump();
                    Require(Find<WrapPanel>(restored, "GoalGroupTabs").Children.Count == 2 &&
                            PropertyChips(restored).Length == reloaded.Rules.Map.Groups[1].Properties.Count,
                        "页面重新挂载不能重建tabs或丢掉正在编辑的组");
                    Radio(restored, "Mode1Radio");
                    Require(reloaded.Rules.Map.Groups.Count == 0, "从存档地图切回装备清空组");
                    restoredWindow.Close();
                    restoredWindow = null;
                    var equipment = new CraftTool();
                    try
                    {
                        equipment.Initialize(host);
                        equipment.Rules.Mode = CraftMode.Single;
                        var equipmentPage = (CraftPage)equipment.CreatePage();
                        restoredWindow = new Window { Content = equipmentPage, Width = 930, Height = 620, ShowActivated = false, ShowInTaskbar = false };
                        restoredWindow.Show(); Pump();
                        Find<ComboBox>(equipmentPage, "PresetCombo").SelectedItem = presetName;
                        Require(equipment.Rules.Mode == CraftMode.Single && equipment.Rules.Map.Groups.Count == 0 &&
                                equipment.Rules.PrimaryAffixes.Single().Text == "地图主词缀一" &&
                                equipment.Rules.CreateGoal().Groups.Single().Properties.Count == 0 &&
                                Tags(equipmentPage, "ExcludeTags").SequenceEqual(["全局排除"]),
                            "装备页加载地图预设仍只使用第一组词缀，排除保持全局，属性不得带入装备");
                    }
                    finally { restoredWindow?.Close(); restoredWindow = null; equipment.OnShutdown(); }
                }
                finally { restoredWindow?.Close(); reloaded.OnShutdown(); }
            });

            Case("删除目标组至少保留一组", () =>
            {
                Click(page, "AddGoalGroupButton");
                Require(tool.Rules.Map.Groups.Count == 3 && Tags(page, "PrimaryTags").Length == 0, "新增第3组为空");
                Click(page, "RemoveGoalGroupButton");
                Require(tool.Rules.Map.Groups.Count == 2 && Tags(page, "PrimaryTags").Single() == "地图主词缀二", "删除末组后选择相邻组");
                Click(page, "RemoveGoalGroupButton");
                Click(page, "RemoveGoalGroupButton");
                Require(tool.Rules.Map.Groups.Count == 1 && !Find<Button>(page, "RemoveGoalGroupButton").IsEnabled &&
                        Tags(page, "PrimaryTags").Single() == "地图主词缀一", "只剩一组时禁用删除且代码也守住下限");
            });

            Case("930×620地图编辑不横溢且内容区和页脚保持", () => CheckLayout(page, window));

            Case("切回装备清除地图条件并恢复单组行为", () =>
            {
                Radio(page, "Mode1Radio");
                Require(tool.Rules.Map.Groups.Count == 0 && tool.Rules.CreateGoal().Groups.Single().Properties.Count == 0 &&
                        tool.Rules.RequiredPrimaryHits == 1 && tool.Rules.RequiredSecondaryHits == 0, "地图多组和属性不得进入装备目标");
                Require(tool.UseExalt && Find<ToggleButton>(page, "ExaltCheck").IsChecked == true &&
                        Find<WrapPanel>(page, "GoalGroupTabs").Visibility == Visibility.Collapsed &&
                        Find<TextBlock>(page, "GoalGroupHint").Visibility == Visibility.Collapsed &&
                        Find<StackPanel>(page, "MapPropertySection").Visibility == Visibility.Collapsed, "地图UI隐藏且装备保持共享崇高选择");
                Radio(page, "Mode3Radio");
                Require(Find<StackPanel>(page, "Mode3Frame").Visibility == Visibility.Visible && tool.Rules.Map.Groups.Count == 0,
                    "原装备模式仍使用单组编辑");
                Radio(page, "Mode5Radio");
                Require(tool.Rules.Map.Groups.Count == 1 && tool.Rules.Map.Groups[0].Properties.Count == 0 &&
                        PropertyChips(page).Length == 0, "再次进地图不复活旧条件");
                Radio(page, "Mode1Radio");
            });
        }
        finally
        {
            tool.DeletePreset(presetName);
            tool.DeletePreset(legacyName);
        }
    }

    private static void CheckLayout(CraftPage page, Window window)
    {
        var originalSize = new Size(window.Width, window.Height);
        window.Width = 930; window.Height = 620;
        Radio(page, "Mode3Radio"); Pump();
        var body = Find<FrameworkElement>(page, "PageBody");
        var expected = new Rect(body.TranslatePoint(new Point(), window), body.RenderSize);
        Radio(page, "Mode5Radio");
        for (var index = 0; index < 8; index++) Click(page, "AddGoalGroupButton");
        Affix(page, "Primary", "用于验证最小窗口长词缀自动换行且不横向溢出的主词缀文本");
        Affix(page, "Secondary", "用于验证最小窗口长词缀自动换行且不横向溢出的次词缀文本");
        Property(page, "more_currency", "79228162514264337593543950334", "79228162514264337593543950335");
        Pump();
        try
        {
            Require(new Rect(body.TranslatePoint(new Point(), window), body.RenderSize) == expected, "PageBody位置和宽高不变");
            var rules = Find<Border>(page, "RulesPanel");
            var scroll = Descendants(rules).OfType<ScrollViewer>().First();
            var viewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
            foreach (var name in new[] { "GoalGroupTabs", "GoalGroupHint", "GoalGroupButtons", "MapPropertySection", "MapPropertyKey", "MapPropertyMin", "MapPropertyMax", "AddMapPropertyButton", "MapPropertyTags", "PrimaryTags", "SecondaryTags" })
            {
                var element = Find<FrameworkElement>(page, name);
                foreach (var child in new[] { element }.Concat(Descendants(element).OfType<FrameworkElement>()).Where(child => child.IsVisible))
                {
                    var left = child.TranslatePoint(new Point(), viewport).X;
                    Require(left >= -1 && left + child.ActualWidth <= viewport.ActualWidth + 1, name + " 的内容不得横向溢出");
                }
            }
            Require(scroll.ExtentWidth <= scroll.ViewportWidth + 1 && scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden,
                "地图规则区不得横向滚动且保持隐藏滚动条");
            scroll.ScrollToBottom(); Pump();
            var secondary = Find<WrapPanel>(page, "SecondaryTags");
            Require(secondary.TranslatePoint(new Point(0, secondary.ActualHeight), viewport).Y <= viewport.ActualHeight + 1,
                "最小窗口可滚动访问主/次词缀");
            var footer = (Grid)Find<TextBlock>(page, "CraftExceptionText").Parent;
            Require(ReferenceEquals(footer.Style, page.FindResource("ToolPageFooter")) && footer.Visibility == Visibility.Visible &&
                    footer.ActualHeight >= 28, "页脚样式、高度和可见性保持");
            var modeScroll = Descendants(Find<Border>(page, "ModePanel")).OfType<ScrollViewer>().Single();
            var delay = Find<Slider>(page, "DelaySlider");
            var delayPosition = delay.TranslatePoint(new Point(), window);
            modeScroll.ScrollToEnd(); Pump();
            CheckMapOptions(page, modeScroll);
            Require(delay.TranslatePoint(new Point(), window) == delayPosition && Find<ToggleButton>(page, "MapExaltCheck").IsVisible,
                "地图选项可滚动访问且延迟滑块固定");
            AppearanceChecks.Snapshot(window, "B2-map-minimum.png");
        }
        finally
        {
            window.Width = originalSize.Width; window.Height = originalSize.Height;
            Pump();
        }
    }

    private static void CheckMapOptions(CraftPage page, ScrollViewer scroll)
    {
        var viewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
        var alch = Find<RadioButton>(page, "MapAlchRadio");
        var chaos = Find<RadioButton>(page, "MapChaosRadio");
        Require(alch.Parent is Grid { ColumnDefinitions.Count: 2 } && ReferenceEquals(alch.Parent, chaos.Parent) &&
                Math.Abs(alch.TranslatePoint(new Point(), viewport).Y - chaos.TranslatePoint(new Point(), viewport).Y) <= 1 &&
                alch.TranslatePoint(new Point(alch.ActualWidth, 0), viewport).X <= chaos.TranslatePoint(new Point(), viewport).X,
            "地图策略须在同一行的两列内互不重叠");
        foreach (var name in new[] { "MapAlchRadio", "MapChaosRadio", "MapExaltCheck" })
        {
            var button = Find<ToggleButton>(page, name);
            var position = button.TranslatePoint(new Point(), viewport);
            Require(button.IsVisible && button.ActualHeight > 0 && position.X >= -1 &&
                    position.X + button.ActualWidth <= viewport.ActualWidth + 1, name + " 应可见且不横溢");
            foreach (var child in Descendants(button).OfType<FrameworkElement>().Where(child => child.IsVisible))
            {
                var left = child.TranslatePoint(new Point(), button).X;
                Require(left >= -1 && left + child.ActualWidth <= button.ActualWidth + 1, name + " 的开关和文字不得裁切或超出所在列");
            }
            Require(position.Y >= -1 && position.Y + button.ActualHeight <= viewport.ActualHeight + 1,
                $"{name} 须完整位于左栏可视区域：top={position.Y:F1}, bottom={position.Y + button.ActualHeight:F1}, viewport={viewport.ActualHeight:F1}");
        }
    }

    private static void Case(string name, Action check)
    {
        try { check(); Console.WriteLine("INFO B2_MAP_UI_CASE PASS " + name); }
        catch (Exception error) { throw new InvalidOperationException("B2地图UI：" + name, error); }
    }

    private static void Property(CraftPage page, string key, string min, string max)
    {
        var combo = Find<ComboBox>(page, "MapPropertyKey");
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == key);
        Find<TextBox>(page, "MapPropertyMin").Text = min;
        Find<TextBox>(page, "MapPropertyMax").Text = max;
        Click(page, "AddMapPropertyButton");
    }

    private static void Affix(CraftPage page, string prefix, string text)
    {
        var input = Find<TextBox>(page, prefix + "Input");
        input.Text = text;
        Click(((Grid)input.Parent).Children.OfType<Button>().Single());
    }

    private static string[] Tags(CraftPage page, string name) => Find<WrapPanel>(page, name).Children.Cast<Border>()
        .Select(border => ((StackPanel)border.Child).Children.OfType<TextBlock>().First().Text).ToArray();
    private static Button[] PropertyChips(CraftPage page) => Find<WrapPanel>(page, "MapPropertyTags").Children.OfType<Button>().ToArray();
    private static void SelectGroup(CraftPage page, int index) => Click((Button)Find<WrapPanel>(page, "GoalGroupTabs").Children[index]);
    private static void Radio(CraftPage page, string name) => Find<RadioButton>(page, name).IsChecked = true;
    private static void Click(CraftPage page, string name) => Click(Find<Button>(page, name));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static T Find<T>(FrameworkElement page, string name) where T : class => page.FindName(name) as T
        ?? throw new InvalidOperationException("找不到控件: " + name);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
