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
            Case("第五模式、策略与崇高开关独立保存", () =>
            {
                var gearBefore = GearJson(tool);
                var gearExaltBefore = tool.UseExalt;
                Radio(page, "Mode5Radio");
                Require(tool.Rules.Mode == CraftMode.Map && tool.Rules.Map.Groups.Count == 1,
                    "选择第五模式显示独立的默认地图目标组");
                Require(Tags(page, "PrimaryTags").Length == 0 && Tags(page, "SecondaryTags").Length == 0 &&
                        Tags(page, "ExcludeTags").Length == 0 && JsonNode.DeepEquals(gearBefore, GearJson(tool)),
                    "首次切地图不复制装备词缀或排除，也不改装备");
                Require(Find<FrameworkElement>(page, "LegacyMapSecondaryPanel").Visibility == Visibility.Collapsed,
                    "新建单池地图组不显示旧次池控件");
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
                    Require(tool.Rules.Map.UseExalt == enabled && tool.UseExalt == gearExaltBefore &&
                            equipmentExalt.IsChecked == gearExaltBefore, "地图开关只改地图");
                    Radio(page, "Mode3Radio");
                    Require(tool.UseExalt == gearExaltBefore && equipmentExalt.IsChecked == gearExaltBefore, "地图切到装备恢复装备崇高");
                    Radio(page, "Mode5Radio");
                    Require(tool.Rules.Map.UseExalt == enabled && mapExalt.IsChecked == enabled, "切回地图恢复地图崇高");
                }
                Radio(page, "Mode3Radio");
                foreach (var enabled in new[] { false, true })
                {
                    equipmentExalt.IsChecked = enabled;
                    Require(tool.UseExalt == enabled && tool.Rules.Map.UseExalt && mapExalt.IsChecked == true, "装备开关只改装备");
                    Radio(page, "Mode5Radio");
                    Require(tool.UseExalt == enabled && tool.Rules.Map.UseExalt && mapExalt.IsChecked == true, "装备切到地图保持独立崇高");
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
                            Find<TextBlock>(page, "GoalGroupHint").Text == "满足任意一组目标即可停止" &&
                            Find<TextBlock>(page, "GoalGroupHint").IsVisible, "组外OR说明单独显示，按钮行只保留组操作");
                }
                finally
                {
                    window.Width = originalSize.Width; window.Height = originalSize.Height;
                    Pump();
                }
            });

            Case("整包坐标和自动存仓仅在整包范围显示", () => CheckBatchControls(page, tool, host, window));

            Case("目标组切换隔离词缀、数量、属性及全局排除", () =>
            {
                foreach (var pool in new[] { "Primary", "Exclude" }) Click(page, "Clear" + pool + "Button");
                Affix(page, "Primary", "地图主词缀一");
                Affix(page, "Exclude", "全局排除");
                Radio(page, "PrimaryHit1");
                Property(page, "more_currency", "90");
                Click(page, "AddGoalGroupButton");
                Require(tool.Rules.Map.Groups.Count == 2 && Tags(page, "PrimaryTags").Length == 0 &&
                        PropertyChips(page).Length == 0 &&
                        Find<RadioButton>(page, "PrimaryHit0").IsChecked == true &&
                        Find<FrameworkElement>(page, "SecondaryPoolSection").Visibility == Visibility.Collapsed,
                    "新增空组并切过去，地图只有一个词缀池");
                Affix(page, "Primary", "地图主词缀二");
                Affix(page, "Primary", "地图主词缀三");
                Radio(page, "PrimaryHit2");
                Property(page, "rarity", "90");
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
                        PropertyChips(page).Single().Content as string == "物品稀有度 ≥ 90" &&
                        Find<RadioButton>(page, "PrimaryHit2").IsChecked == true &&
                        Tags(page, "ExcludeTags").SequenceEqual(["全局排除"]) &&
                        tool.Rules.Map.ExcludeAffixes.Single().Text == "全局排除", "组2及地图全局排除恢复");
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
                    Property(page, keys[index], "30.25");
                    var property = tool.Rules.Map.Groups[1].Properties[^1];
                    Require(property.Key == keys[index] && property.Min == 30.25m && property.Max is null &&
                            PropertyChips(page)[^1].Content as string == labels[index] + " ≥ 30.25", "属性键/数值与chip一致");
                    var count = tool.Rules.Map.Groups[1].Properties.Count;
                    Click(PropertyChips(page)[^1]);
                    Require(tool.Rules.Map.Groups[1].Properties.Count == count - 1 &&
                            tool.Rules.Map.Groups[0].Properties.Count == 1, "点击属性chip仅删除当前组条件");
                }
                Property(page, "pack_size", "50");
                Require(tool.Rules.Map.Groups[1].Properties[^1].Min == 50 &&
                        PropertyChips(page)[^1].Content as string == "怪物群大小 ≥ 50", "最低值条件");
                var beforeEmpty = PropertyChips(page).Length;
                Property(page, "quantity", "");
                Require(Find<TextBlock>(page, "CraftExceptionText").Text.Contains("请填写最低值", StringComparison.Ordinal) &&
                        PropertyChips(page).Length == beforeEmpty, "空最低值拒绝且不新增条件");
            });

            Case("非法属性与键盘粘贴校验不污染规则", () =>
            {
                var before = CraftPreset.FromRules(tool.Rules).ToJson();
                var beforeCount = PropertyChips(page).Length;
                foreach (var (min, error) in new[] { ("", "请填写最低值。"), ("  ", "请填写最低值。"),
                    ("abc", "数字"), ("1e3", "数字"), ("79228162514264337593543950336", "数字") })
                {
                    Property(page, "quantity", min);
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
                Property(page, "quantity", "40");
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
                var savedPreset = host.Storage.LoadPreset(presetName)!;
                Require(host.Storage.LoadRules()!["mode"]!.GetValue<int>() == 5 && savedPreset.Count == 1 &&
                        JsonNode.DeepEquals(expected["map"], savedPreset["map"]), "保存地图预设只写地图段");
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
                    Require(JsonNode.DeepEquals(expected, CraftPreset.FromRules(reloaded.Rules).ToJson()) &&
                            Find<RadioButton>(restored, "MapChaosRadio").IsChecked == true, "地图载入无map旧预设保持当前地图");
                    Find<ComboBox>(restored, "PresetCombo").SelectedItem = presetName;
                    Require(JsonNode.DeepEquals(expected, CraftPreset.FromRules(reloaded.Rules).ToJson()) &&
                            Find<WrapPanel>(restored, "GoalGroupTabs").Children.Count == 2 &&
                            Find<RadioButton>(restored, "MapChaosRadio").IsChecked == true, "地图预设恢复全部组和策略");
                    SelectGroup(restored, 1);
                    Require(PropertyChips(restored).Any(chip => (string)chip.Content == "怪物群大小 ≥ 50") &&
                            reloaded.Rules.Map.Groups[1].Properties.Single(property => property.Key == "pack_size").Min == 50,
                        "最低值经存储恢复");
                    restoredWindow.Content = null; Pump();
                    restoredWindow.Content = restored; Pump();
                    Require(Find<WrapPanel>(restored, "GoalGroupTabs").Children.Count == 2 &&
                            PropertyChips(restored).Length == reloaded.Rules.Map.Groups[1].Properties.Count,
                        "页面重新挂载不能重建tabs或丢掉正在编辑的组");
                    Radio(restored, "Mode1Radio");
                    Require(reloaded.Rules.Map.Groups.Count == 2, "从存档地图切回装备保留地图组");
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
                        var gearBeforePreset = GearJson(equipment);
                        var mapBeforePreset = MapJson(equipment);
                        Find<ComboBox>(equipmentPage, "PresetCombo").SelectedItem = presetName;
                        Require(equipment.Rules.Mode == CraftMode.Single && equipment.Rules.Map.Groups.Count == 2 &&
                                JsonNode.DeepEquals(gearBeforePreset, GearJson(equipment)) && JsonNode.DeepEquals(mapBeforePreset, MapJson(equipment)) &&
                                equipment.Rules.CreateGoal().Groups.Single().Properties.Count == 0 &&
                                Tags(equipmentPage, "ExcludeTags").SequenceEqual(equipment.Rules.ExcludeAffixes.Select(rule => rule.Text)),
                            "装备页加载地图预设不改变装备，地图组、属性和排除不得进入装备");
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

            Case("切回装备使用装备单组且保留全部地图条件", () =>
            {
                var mapBefore = MapJson(tool);
                Radio(page, "Mode1Radio");
                Require(JsonNode.DeepEquals(mapBefore, MapJson(tool)) && tool.Rules.CreateGoal().Groups.Single().Properties.Count == 0 &&
                        tool.Rules.RequiredPrimaryHits == 1 && tool.Rules.RequiredSecondaryHits == 0, "地图多组和属性不得进入装备目标");
                Require(tool.UseExalt && Find<ToggleButton>(page, "ExaltCheck").IsChecked == true &&
                        Find<WrapPanel>(page, "GoalGroupTabs").Visibility == Visibility.Collapsed &&
                        Find<TextBlock>(page, "GoalGroupHint").Visibility == Visibility.Collapsed &&
                        Find<StackPanel>(page, "MapPropertySection").Visibility == Visibility.Collapsed, "地图UI隐藏且装备保持自身崇高选择");
                Radio(page, "Mode3Radio");
                Require(Find<StackPanel>(page, "Mode3Frame").Visibility == Visibility.Visible && JsonNode.DeepEquals(mapBefore, MapJson(tool)),
                    "原装备模式仍使用单组编辑");
                Radio(page, "Mode5Radio");
                Require(JsonNode.DeepEquals(mapBefore, MapJson(tool)) &&
                        PropertyChips(page).Length == tool.Rules.Map.Groups[0].Properties.Count, "再次进地图完整恢复原条件");
                Radio(page, "Mode1Radio");
            });
            CheckConfigurationIsolation(page, tool, host);
            Case("旧地图次池在浏览、切页保存和重新加载后保持原判定", () => CheckLegacyMapSecondary(host));
        }
        finally
        {
            tool.DeletePreset(presetName);
            tool.DeletePreset(legacyName);
        }
    }

    private static void CheckLegacyMapSecondary(ToolHost host)
    {
        var original = host.Storage.LoadRules()!;
        var legacy = JsonNode.Parse("""
            {"mode":5,"map":{"goal_groups":[
              {"primary_affixes":["地图甲"],"primary_hit_count":1,"secondary_affixes":["旧条件甲"],"secondary_hit_count":1},
              {"primary_affixes":["地图乙"],"primary_hit_count":1,"secondary_affixes":["旧条件乙"],"secondary_hit_count":1}]}}
            """)!.AsObject();
        const string mapB = "物品类别: 地图\n稀有度: 稀有\n样张\n--------\n{ 前缀属性 \"地图乙\" }\n+15";
        var onlyA = AffixEngine.ParseItem(mapB.Replace("地图乙", "地图甲", StringComparison.Ordinal));
        var onlyB = AffixEngine.ParseItem(mapB);
        var bothB = AffixEngine.ParseItem(mapB + "\n{ 后缀属性 \"旧条件乙\" }\n+10");
        var presetName = "legacy-map-pool-" + Guid.NewGuid().ToString("N");
        try
        {
            host.Storage.SaveRules(legacy);
            host.Storage.SavePreset(presetName, legacy);
            WithRestartedPage(host, (page, tool) =>
            {
                CheckGoal(tool, false);
                CheckHint(page, "旧条件甲");
                SelectGroup(page, 1);
                CheckHint(page, "旧条件乙");
                SelectGroup(page, 0);
                Radio(page, "Mode3Radio");
                Require(!Find<FrameworkElement>(page, "LegacyMapSecondaryPanel").IsVisible, "装备页不显示旧地图次池");
                Radio(page, "Mode5Radio");
                CheckGoal(tool, false);
                tool.OnDeactivate();
            });
            WithRestartedPage(host, (page, tool) =>
            {
                CheckGoal(tool, false);
                Find<ComboBox>(page, "PresetCombo").SelectedItem = presetName;
                SelectGroup(page, 1);
                CheckHint(page, "旧条件乙");
                Click(page, "RemoveLegacyMapSecondaryButton");
                Require(!Find<FrameworkElement>(page, "LegacyMapSecondaryPanel").IsVisible, "移除后恢复单池显示");
                CheckGoal(tool, true);
                tool.OnDeactivate();
            });
            var stored = new CraftRules { Mode = CraftMode.Map };
            CraftPreset.FromJson(host.Storage.LoadRules()!, isRulesFile: true).ApplyMapTo(stored);
            Require(!stored.CreateGoal().Meets(onlyA).Matched && stored.CreateGoal().Meets(onlyB).Matched &&
                    host.Storage.LoadPreset(presetName)!["map"]!["goal_groups"]![1]!["secondary_hit_count"]!.GetValue<int>() == 1,
                "仅当前草稿的第二组显式转为单池，原预设保持双池");
        }
        finally
        {
            host.Storage.DeletePreset(presetName);
            host.Storage.SaveRules(original);
        }

        void CheckGoal(CraftTool tool, bool secondRemoved)
        {
            var goal = tool.Rules.CreateSnapshot().ActiveGoal!;
            Require(!goal.Meets(onlyA).Matched && goal.Meets(onlyB).Matched == secondRemoved && goal.Meets(bothB).Matched,
                "地图判定必须保留两个组各自的次池，只有明确移除时才放宽当前组");
        }

        static void CheckHint(CraftPage page, string term)
        {
            var hint = Find<TextBlock>(page, "LegacyMapSecondaryText");
            Require(hint.IsVisible && hint.Text.Contains(term) && hint.Text.Contains("1"),
                "当前组必须显示旧次词缀和要求命中数");
        }
    }

    private static JsonObject GearJson(CraftTool tool)
    {
        var data = CraftPreset.FromRules(tool.Rules).ToJson();
        data.Remove("map");
        // 页面切换检查共享编辑值；Single 保存快照固定1/0由独立用例验证。
        data["primary_hit_count"] = tool.Rules.PrimaryHitCount;
        data["secondary_hit_count"] = tool.Rules.SecondaryHitCount;
        data["use_exalt"] = tool.UseExalt;
        return data;
    }

    private static JsonNode MapJson(CraftTool tool) => CraftPreset.FromRules(tool.Rules).ToJson()["map"]!.DeepClone();

    private static void CheckConfigurationIsolation(CraftPage page, CraftTool tool, ToolHost host)
    {
        var prefix = "stage1-" + Guid.NewGuid().ToString("N");
        JsonNode? expectedMap = null;
        JsonObject? expectedGear = null;
        try
        {
            Case("阶段1 三组地图逐字段跨四装备模式往返且装备共享", () =>
            {
                Radio(page, "Mode3Radio");
                foreach (var pool in new[] { "Primary", "Secondary", "Exclude" }) Click(page, "Clear" + pool + "Button");
                Affix(page, "Primary", "装备主甲"); Affix(page, "Primary", "装备主乙");
                Affix(page, "Secondary", "装备次"); Affix(page, "Exclude", "装备排除");
                Radio(page, "PrimaryHit1"); Radio(page, "SecondaryHit1");
                Find<ToggleButton>(page, "ExaltCheck").IsChecked = false;
                expectedGear = GearJson(tool);

                Radio(page, "Mode5Radio");
                while (tool.Rules.Map.Groups.Count > 1) Click(page, "RemoveGoalGroupButton");
                foreach (var pool in new[] { "Primary", "Exclude" }) Click(page, "Clear" + pool + "Button");
                foreach (var chip in PropertyChips(page)) Click(chip);
                Radio(page, "PrimaryHit0");
                Property(page, "more_currency", "90"); Property(page, "rarity", "140");
                Click(page, "AddGoalGroupButton");
                Affix(page, "Primary", "地图词甲"); Affix(page, "Primary", "地图词乙"); Radio(page, "PrimaryHit2");
                Click(page, "AddGoalGroupButton");
                Property(page, "pack_size", "35.25");
                Affix(page, "Primary", "地图词甲");
                Radio(page, "PrimaryHit1");
                Require(Find<FrameworkElement>(page, "SecondaryPoolSection").Visibility == Visibility.Collapsed,
                    "地图模式不显示次词缀池");
                Affix(page, "Exclude", "地图排除甲"); Affix(page, "Exclude", "地图排除乙");
                Radio(page, "MapChaosRadio"); Find<ToggleButton>(page, "MapExaltCheck").IsChecked = true;
                expectedMap = MapJson(tool);
                Require(tool.Rules.Validate().Ok && JsonNode.DeepEquals(expectedGear, GearJson(tool)), "三组地图编辑不影响装备任何字段");

                foreach (var mode in new[] { 1, 2, 3, 4 })
                {
                    Radio(page, $"Mode{mode}Radio");
                    Require(JsonNode.DeepEquals(expectedGear, GearJson(tool)) && JsonNode.DeepEquals(expectedMap, MapJson(tool)) &&
                            Tags(page, "PrimaryTags").SequenceEqual(["装备主甲", "装备主乙"]) &&
                            Tags(page, "SecondaryTags").SequenceEqual(["装备次"]) && Tags(page, "ExcludeTags").SequenceEqual(["装备排除"]),
                        "装备模式切入恢复共享装备字段，地图逐字段不变：" + mode);
                    Require(tool.Rules.RequiredPrimaryHits == 1 && tool.Rules.RequiredSecondaryHits == (mode == 1 ? 0 : 1), "单通货保持执行1/0，其余用装备数量");
                    Radio(page, "Mode5Radio");
                    CheckMapEditor(page, tool);
                    Require(JsonNode.DeepEquals(expectedMap, MapJson(tool)) && JsonNode.DeepEquals(expectedGear, GearJson(tool)),
                        "每次回地图后组、属性、词缀、数量、排除、策略、崇高全部一致：" + mode);
                }
                foreach (var mode in new[] { 1, 2, 3, 4, 5 }) Radio(page, $"Mode{mode}Radio");
                Require(JsonNode.DeepEquals(expectedMap, MapJson(tool)) && JsonNode.DeepEquals(expectedGear, GearJson(tool)), "连续1→2→3→4→5也不重置两段");
                Radio(page, "MapAlchRadio"); Find<ToggleButton>(page, "MapExaltCheck").IsChecked = false;
                Affix(page, "Exclude", "地图后续排除");
                Require(JsonNode.DeepEquals(expectedGear, GearJson(tool)), "地图策略、崇高、排除编辑均不改装备");
                expectedMap = MapJson(tool);
                Radio(page, "Mode3Radio");
                Find<ToggleButton>(page, "ExaltCheck").IsChecked = true;
                Affix(page, "Exclude", "装备后续排除"); Radio(page, "PrimaryHit2");
                Require(JsonNode.DeepEquals(expectedMap, MapJson(tool)), "装备数量、排除、崇高编辑均不改地图");
                Find<ToggleButton>(page, "ExaltCheck").IsChecked = false;
                expectedGear = GearJson(tool);
                Radio(page, "Mode5Radio");
                Radio(page, "MapChaosRadio"); Find<ToggleButton>(page, "MapExaltCheck").IsChecked = true;
                expectedMap = MapJson(tool);
            });

            Case("阶段1 同一data新工具和新页面完整恢复两段", () =>
            {
                tool.SaveEditedState();
                var savedRules = host.Storage.LoadRules()!;
                Require(savedRules.ContainsKey("map") && new[] { "primary_affixes", "primary_hit_count",
                        "secondary_affixes", "secondary_hit_count", "exclude_affixes" }.All(savedRules.ContainsKey),
                    "rules.json保存完整装备根字段与map段");
                WithRestartedPage(host, (restored, restarted) =>
                {
                    Require(restarted.Rules.Mode == CraftMode.Map && JsonNode.DeepEquals(expectedGear, GearJson(restarted)) &&
                            JsonNode.DeepEquals(expectedMap, MapJson(restarted)), "重启后逐字段恢复装备与三组地图");
                    CheckMapEditor(restored, restarted);
                    foreach (var mode in new[] { 1, 2, 3, 4 })
                    {
                        Radio(restored, $"Mode{mode}Radio");
                        Require(JsonNode.DeepEquals(expectedGear, GearJson(restarted)) && JsonNode.DeepEquals(expectedMap, MapJson(restarted)),
                            "重启后四装备模式仍共享同一套配置：" + mode);
                    }
                    Radio(restored, "Mode5Radio");
                    Require(JsonNode.DeepEquals(expectedMap, MapJson(restarted)), "重启再切回地图不变");
                });
            });

            Case("阶段1 地图装备预设按当前段恢复且旧预设无map不覆盖", () =>
            {
                tool.SavePreset(prefix + "-map");
                var mapJson = host.Storage.LoadPreset(prefix + "-map")!;
                Require(mapJson.Count == 1 && JsonNode.DeepEquals(mapJson["map"], expectedMap), "地图预设JSON不含任何装备字段");
                Radio(page, "Mode3Radio"); Affix(page, "Primary", "装备后来编辑");
                var gearBeforeMapPreset = GearJson(tool);
                ApplyPreset(page, tool.LoadPreset(prefix + "-map")!);
                Require(JsonNode.DeepEquals(gearBeforeMapPreset, GearJson(tool)) && JsonNode.DeepEquals(expectedMap, MapJson(tool)),
                    "装备模式加载地图预设时，装备数量、主次池、排除、崇高和地图全部不变");
                Radio(page, "Mode5Radio"); Radio(page, "MapAlchRadio");
                Find<ToggleButton>(page, "MapExaltCheck").IsChecked = false;
                Affix(page, "Exclude", "预设加载前地图排除");
                var beforeParse = CraftPreset.FromRules(tool.Rules).ToJson();
                var mapPreset = tool.LoadPreset(prefix + "-map")!;
                Require(JsonNode.DeepEquals(beforeParse, CraftPreset.FromRules(tool.Rules).ToJson()), "LoadPreset 只解析返回，不提前应用任一段");
                ApplyPreset(page, mapPreset);
                Require(JsonNode.DeepEquals(expectedMap, MapJson(tool)) && JsonNode.DeepEquals(gearBeforeMapPreset, GearJson(tool)),
                    "地图预设恢复地图全部字段，保留后续装备编辑");

                Radio(page, "Mode3Radio"); tool.SavePreset(prefix + "-gear");
                var gearJson = host.Storage.LoadPreset(prefix + "-gear")!;
                Require(!gearJson.ContainsKey("map") && gearJson.Count == 5, "装备预设JSON只含五个装备字段，不补写地图空组");
                Affix(page, "Secondary", "预设加载前装备次"); Radio(page, "SecondaryHit2");
                Radio(page, "Mode5Radio"); Affix(page, "Exclude", "装备预设之后地图编辑");
                Find<ToggleButton>(page, "MapExaltCheck").IsChecked = false;
                var mapBeforeGearPreset = MapJson(tool);
                var gearBeforeWrongMode = GearJson(tool);
                ApplyPreset(page, tool.LoadPreset(prefix + "-gear")!);
                Require(JsonNode.DeepEquals(mapBeforeGearPreset, MapJson(tool)) && JsonNode.DeepEquals(gearBeforeWrongMode, GearJson(tool)),
                    "地图模式加载装备预设时，地图所有组、属性、词缀、计数、排除、混沌策略、崇高均保持");
                Radio(page, "Mode3Radio"); ApplyPreset(page, tool.LoadPreset(prefix + "-gear")!);
                Require(JsonNode.DeepEquals(gearBeforeMapPreset, GearJson(tool)) && JsonNode.DeepEquals(mapBeforeGearPreset, MapJson(tool)),
                    "装备预设恢复装备全部字段，保留后续地图编辑");
                Radio(page, "Mode5Radio");
                host.Storage.SavePreset(prefix + "-old", new JsonObject { ["primary_affixes"] = new JsonArray("旧装备"), ["primary_hit_count"] = 1 });
                beforeParse = CraftPreset.FromRules(tool.Rules).ToJson();
                ApplyPreset(page, tool.LoadPreset(prefix + "-old")!);
                Require(JsonNode.DeepEquals(beforeParse, CraftPreset.FromRules(tool.Rules).ToJson()), "地图模式加载无map旧预设不改变地图或装备");
                Radio(page, "Mode3Radio");
                ApplyPreset(page, CraftPreset.FromJson(new JsonObject { ["map"] = new JsonObject() }));
                Require(JsonNode.DeepEquals(beforeParse, CraftPreset.FromRules(tool.Rules).ToJson()), "装备模式加载无装备段预设不改变当前段");
                Radio(page, "Mode5Radio");
            });

            Case("阶段1 空地图组保存重启保留且只阻止地图启动", () =>
            {
                Click(page, "AddGoalGroupButton");
                var count = tool.Rules.Map.Groups.Count;
                var mapDraft = MapJson(tool);
                var gearBefore = GearJson(tool);
                tool.SaveEditedState(); tool.SavePreset(prefix + "-draft");
                WithRestartedPage(host, (restored, restarted) =>
                {
                    Require(restarted.Rules.Map.Groups.Count == count && JsonNode.DeepEquals(mapDraft, MapJson(restarted)), "新页面重启保留新增空组");
                    Require(!restarted.Rules.Validate().Ok && restarted.Rules.Validate().Message.Contains("请先配置目标组", StringComparison.Ordinal),
                        "地图启动时才报请先配置目标组");
                    SelectGroup(restored, count - 1);
                    Require(Tags(restored, "PrimaryTags").Length == 0 && Tags(restored, "SecondaryTags").Length == 0 &&
                            PropertyChips(restored).Length == 0, "新增组草稿各字段仍为空");
                    Radio(restored, "Mode1Radio");
                    Require(restarted.Rules.Validate().Ok && JsonNode.DeepEquals(gearBefore, GearJson(restarted)) &&
                            JsonNode.DeepEquals(mapDraft, MapJson(restarted)), "地图草稿不阻塞装备启动校验，装备配置保持");
                });
                Click(page, "RemoveGoalGroupButton");
            });
            Case("阶段1 零组地图草稿加载和切换不隐式新增组", () =>
            {
                var original = host.Storage.LoadRules()!;
                var draft = (JsonObject)original.DeepClone();
                draft["map"]!["goal_groups"] = new JsonArray();
                host.Storage.SaveRules(draft);
                try
                {
                    WithRestartedPage(host, (restored, restarted) =>
                    {
                        var map = MapJson(restarted);
                        Require(restarted.Rules.Map.Groups.Count == 0 && Find<WrapPanel>(restored, "GoalGroupTabs").Children.Count == 0,
                            "显示零组草稿时不改变已保存的组数");
                        Radio(restored, "Mode1Radio"); Radio(restored, "Mode5Radio");
                        Require(JsonNode.DeepEquals(map, MapJson(restarted)), "零组草稿跨模式往返逐字段不变");
                        Click(restored, "AddGoalGroupButton");
                        Require(restarted.Rules.Map.Groups.Count == 1 && Tags(restored, "PrimaryTags").Length == 0,
                            "显式点击新增后才添加空组");
                    });
                }
                finally { host.Storage.SaveRules(original); }
            });
        }
        finally
        {
            foreach (var suffix in new[] { "-map", "-gear", "-old", "-draft" }) tool.DeletePreset(prefix + suffix);
        }
    }

    private static void CheckMapEditor(CraftPage page, CraftTool tool)
    {
        Require(Tags(page, "ExcludeTags").SequenceEqual(tool.Rules.Map.ExcludeAffixes.Select(rule => rule.Text)) &&
                Find<ToggleButton>(page, "MapExaltCheck").IsChecked == tool.Rules.Map.UseExalt &&
                Find<RadioButton>(page, "MapChaosRadio").IsChecked == (tool.Rules.Map.Strategy == MapStrategy.ChaosExalt), "地图排除、策略、崇高显示来自地图段");
        for (var index = 0; index < tool.Rules.Map.Groups.Count; index++)
        {
            SelectGroup(page, index);
            var group = tool.Rules.Map.Groups[index];
            Require(Tags(page, "PrimaryTags").SequenceEqual(group.PrimaryAffixes.Select(rule => rule.Text)) &&
                    Find<FrameworkElement>(page, "SecondaryPoolSection").Visibility == Visibility.Collapsed &&
                    Find<RadioButton>(page, "PrimaryHit" + group.RequiredPrimaryHits).IsChecked == true &&
                    PropertyChips(page).Length == group.Properties.Count, "地图各组编辑器恢复对应字段：" + index);
        }
    }

    private static void WithRestartedPage(ToolHost host, Action<CraftPage, CraftTool> check)
    {
        var restarted = new CraftTool();
        Window? window = null;
        try
        {
            restarted.Initialize(host);
            restarted.LoadSettings(JsonSerializer.SerializeToElement(host.Storage.LoadSettings()["craft"]));
            var page = (CraftPage)restarted.CreatePage();
            window = new Window { Content = page, Width = 930, Height = 620, ShowActivated = false, ShowInTaskbar = false };
            window.Show(); Pump();
            check(page, restarted);
        }
        finally { window?.Close(); restarted.OnShutdown(); }
    }

    private static void ApplyPreset(CraftPage page, CraftPreset preset)
        => typeof(CraftPage).GetMethod("ApplyPreset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(page, [preset]);

    private static void CheckLayout(CraftPage page, Window window)
    {
        var originalSize = new Size(window.Width, window.Height);
        window.Width = 930; window.Height = 620;
        Radio(page, "Mode3Radio"); Pump();
        var body = Find<FrameworkElement>(page, "PageBody");
        var expected = new Rect(body.TranslatePoint(new Point(), window), body.RenderSize);
        Radio(page, "Mode5Radio");
        for (var index = 0; index < 8; index++) Click(page, "AddGoalGroupButton");
        Affix(page, "Primary", "用于验证最小窗口长词缀自动换行且不横向溢出的词缀文本");
        Property(page, "more_currency", "79228162514264337593543950334");
        Pump();
        try
        {
            Require(new Rect(body.TranslatePoint(new Point(), window), body.RenderSize) == expected, "PageBody位置和宽高不变");
            var rules = Find<Border>(page, "RulesPanel");
            var scroll = Descendants(rules).OfType<ScrollViewer>().First();
            var viewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
            foreach (var name in new[] { "GoalGroupTabs", "GoalGroupHint", "GoalGroupButtons", "MapPropertySection", "MapPropertyKey", "MapPropertyMin", "AddMapPropertyButton", "MapPropertyTags", "PrimaryTags", "SecondaryTags" })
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
            var primaryTags = Find<WrapPanel>(page, "PrimaryTags");
            Require(primaryTags.TranslatePoint(new Point(0, primaryTags.ActualHeight), viewport).Y <= viewport.ActualHeight + 1,
                "最小窗口可滚动访问词缀");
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

    private static void CheckBatchControls(CraftPage page, CraftTool tool, ToolHost host, Window window)
    {
        var gearCoordinate = tool.Coordinates[CraftSlot.Item];
        var backpack = Find<StackPanel>(page, "MapBackpackSection");
        var equipment = Find<StackPanel>(page, "ItemCoordSection");
        var stash = Find<ToggleButton>(page, "MapStashCheck");
        var scroll = Descendants(Find<Border>(page, "CurrencyPanel")).OfType<ScrollViewer>().Single();
        scroll.ScrollToTop();
        Pump();
        var viewport = Descendants(scroll).OfType<ScrollContentPresenter>().First();
        Require(Find<RadioButton>(page, "MapSingleRadio").IsChecked == true &&
                equipment.IsVisible && !backpack.IsVisible && !stash.IsVisible, "旧配置默认单张和装备坐标");
        CheckVisible(Find<RadioButton>(page, "MapSingleRadio"));
        CheckVisible(Find<RadioButton>(page, "MapBatchRadio"));
        Radio(page, "MapBatchRadio");
        Require(tool.BatchMaps && backpack.IsVisible && !equipment.IsVisible &&
                stash.IsVisible && stash.IsChecked == false, "整包显示两点录制和默认关闭的存仓开关");

        stash.IsChecked = true;
        var hint = Find<TextBlock>(page, "MapStashHint");
        foreach (var control in new FrameworkElement[]
                 { Find<Button>(page, "MapFirstCoordButton"), Find<Button>(page, "MapLastCoordButton"), stash, hint })
        {
            control.BringIntoView();
            Pump();
            CheckVisible(control);
        }
        Require(tool.StashMaps && hint.Text.Contains("打开仓库", StringComparison.Ordinal), "存仓启用时提示前置条件");
        AppearanceChecks.Snapshot(window, "地图整包与存仓.png");

        Click(page, "MapFirstCoordButton");
        Require(host.Coordinates.ActiveSlot?.SlotId == CraftSlot.MapBackpackFirst, "左上按钮使用整包独立槽位");
        Click(page, "MapLastCoordButton");
        Require(host.Coordinates.ActiveSlot?.SlotId == CraftSlot.MapBackpackLast, "右下按钮使用整包独立槽位");
        using var settingsBytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(settingsBytes)) tool.SaveSettings(writer);
        using var settings = JsonDocument.Parse(settingsBytes.ToArray());
        var restored = new CraftTool();
        restored.LoadSettings(settings.RootElement);
        Require(restored.BatchMaps && restored.StashMaps, "整包和存仓应独立于地图预设保存");
        Radio(page, "MapSingleRadio");
        Require(!tool.BatchMaps && host.Coordinates.ActiveSlot is null && equipment.IsVisible &&
                !backpack.IsVisible && tool.Coordinates[CraftSlot.Item] == gearCoordinate,
            "切回单张时取消隐藏角点的录制并恢复原装备坐标");

        Radio(page, "MapBatchRadio");
        stash.IsChecked = false;
        Radio(page, "MapSingleRadio");
        scroll.ScrollToTop();
        Pump();

        void CheckVisible(FrameworkElement control)
        {
            var topLeft = control.TranslatePoint(new Point(), viewport);
            Require(control.IsVisible && topLeft.X >= -1 && topLeft.X + control.ActualWidth <= viewport.ActualWidth + 1 &&
                    topLeft.Y >= -1 && topLeft.Y + control.ActualHeight <= viewport.ActualHeight + 1,
                control.Name + " 应可访问且布局完整");
        }
    }

    private static void Case(string name, Action check)
    {
        try { check(); Console.WriteLine("INFO B2_MAP_UI_CASE PASS " + name); }
        catch (Exception error) { throw new InvalidOperationException("B2地图UI：" + name, error); }
    }

    private static void Property(CraftPage page, string key, string min)
    {
        var combo = Find<ComboBox>(page, "MapPropertyKey");
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == key);
        Find<TextBox>(page, "MapPropertyMin").Text = min;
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
