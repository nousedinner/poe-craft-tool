using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ShiKe.Host;
using ShiKe.Services;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.Craft;
using ShiKe.Tools.KeyLoop;

internal static class UiArchitectureChecks
{
    // 无页面的配置/生命周期验证；不启动任何输入任务、热键或网络请求。
    public static void Run()
    {
        var legacy = CraftPreset.FromJson(JsonNode.Parse("""
            {"primary_affixes":["生命",{"text":"护甲"}],"primary_hit_count":2,
             "secondary_affixes":[{"text":"抗性"}],"secondary_hit_count":1,
             "exclude_affixes":["反射"]}
            """)!.AsObject());
        Require(legacy.PrimaryAffixes.SequenceEqual(["生命", "护甲"]) &&
                legacy.SecondaryAffixes.SequenceEqual(["抗性"]) && legacy.ExcludeAffixes.Single() == "反射",
            "预设移出页面后仍须兼容字符串和字典词缀");
        Require(JsonNode.DeepEquals(legacy.ToJson(), CraftPreset.FromJson(legacy.ToJson()).ToJson()),
            "预设字段必须稳定往返");
        var rules = new CraftRules { Mode = CraftMode.Single, PrimaryHitCount = 3, SecondaryHitCount = 2 };
        rules.PrimaryAffixes.Add(new AffixRule { Text = "生命" });
        var snapshot = CraftPreset.FromRules(rules);
        rules.PrimaryAffixes.Clear();
        Require(snapshot.PrimaryHitCount == 1 && snapshot.SecondaryHitCount == 0 && snapshot.PrimaryAffixes.Single() == "生命",
            "单通货预设按主1次0保存，并且快照不随后续编辑改变");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { WithIsolatedHost(CheckWithoutPage); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(20)), "无页面配置检查超时");
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    private static void CheckWithoutPage(ToolHost host)
    {
        var craft = new CraftTool();
        var clicker = new ClickerTool();
        var keyLoop = new KeyLoopTool();
        ITool[] tools = [craft, clicker, keyLoop];
        try
        {
            foreach (var tool in tools) tool.Initialize(host);
            clicker.IntervalMs = 81;
            clicker.MouseButton = ClickerMouseButton.Right;
            clicker.OnDeactivate();
            keyLoop.Slots[0].DelaySeconds = 2.7;
            keyLoop.Slots[0].Key = "NumPad2";
            keyLoop.OnDeactivate();
            var saved = host.Storage.LoadSettings();
            Require(saved["clicker"]!["interval_ms"]!.GetValue<int>() == 81 &&
                    saved["clicker"]!["button"]!.GetValue<string>() == "right",
                "未创建页面时连点配置也必须独立保存");
            Require(saved["keyloop"]!["slots"]![0]!["delay_s"]!.GetValue<double>() == 2.7 &&
                    saved["keyloop"]!["slots"]![0]!["key"]!.GetValue<string>() == "NumPad2",
                "未创建页面时循环配置也必须独立保存");

            craft.Rules.Mode = CraftMode.AltAug;
            craft.Rules.PrimaryHitCount = 1;
            craft.Rules.PrimaryAffixes.Add(new AffixRule { Text = "无页面预设" });
            craft.SavePreset("无页面预设");
            Require(craft.LoadPreset("无页面预设")!.PrimaryAffixes.Single() == "无页面预设",
                "预设数据保存和加载不应要求创建WPF页面");

            var before = ReadFiles(host.Storage.DataDir);
            craft.SaveEditedState();
            craft.SaveAuxiliaryState();
            Require(SameFiles(before, ReadFiles(host.Storage.DataDir)),
                "未创建编辑页不能因附属状态保存新增rules文件");
            host.Storage.ReadOnlyForUpdateValidation = true;
            foreach (var tool in tools) tool.OnShutdown();
            Require(SameFiles(before, ReadFiles(host.Storage.DataDir)),
                "关闭生命周期只停止任务，不能读页面或写只读配置");
        }
        finally { foreach (var tool in tools) tool.OnShutdown(); }
    }

    // 放在既有真实WPF外观验证末尾，复用同一个Application。Craft页此时保持挂载。
    public static void CheckPages(CraftPage craftPage, CraftTool craft, ClickerPage clickerPage,
        ClickerTool clicker, KeyLoopPage keyLoopPage, KeyLoopTool keyLoop, StorageService storage)
    {
        Require(craftPage.IsLoaded, "即时编辑验证需要已加载的洗装页");
        var rulesPath = Path.Combine(storage.DataDir, "rules.json");
        var beforeRules = File.ReadAllBytes(rulesPath);
        var beforeSettings = File.ReadAllBytes(Path.Combine(storage.DataDir, "settings.json"));
        Find<RadioButton>(craftPage, "Mode2Radio").IsChecked = true;
        Find<RadioButton>(craftPage, "PrimaryHit3").IsChecked = true;
        Find<RadioButton>(craftPage, "SecondaryHit3").IsChecked = true;
        Find<Slider>(craftPage, "DelaySlider").Value = 79;
        Find<RadioButton>(craftPage, "Mode2ScourAlch").IsChecked = true;
        Find<ToggleButton>(craftPage, "ExaltCheck").IsChecked = true;
        Require(craft.Rules.Mode == CraftMode.AltAug && craft.Rules.PrimaryHitCount == 3 &&
                craft.Rules.SecondaryHitCount == 3 && craft.DelayMs == 79 && craft.Mode2ScourAlch && craft.UseExalt,
            "编辑立即进入工具配置，不需要Collect或热键回读；超限数量仍可编辑");
        var input = Find<TextBox>(craftPage, "PrimaryInput");
        input.Text = "即时编辑验证";
        var addButton = ((Grid)input.Parent).Children.OfType<Button>().Single();
        addButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(craft.Rules.PrimaryAffixes.Any(rule => rule.Text == "即时编辑验证"),
            "新词缀必须立即进入无控件规则状态");
        var tags = Find<WrapPanel>(craftPage, "PrimaryTags");
        var added = (StackPanel)((Border)tags.Children[^1]).Child;
        var remove = added.Children.OfType<TextBlock>().Last();
        remove.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Require(craft.Rules.PrimaryAffixes.All(rule => rule.Text != "即时编辑验证"),
            "移除词缀必须立即更新规则");
        Find<RadioButton>(craftPage, "Mode1Radio").IsChecked = true;
        Find<RadioButton>(craftPage, "SingleCustomRadio").IsChecked = true;
        Require(craft.Rules.RequiredPrimaryHits == 1 && craft.Rules.RequiredSecondaryHits == 0 &&
                craft.Rules.SingleCurrency == Currency.Custom,
            "单通货切换和币种选择必须即时同步并保留主1次0");
        Find<RadioButton>(craftPage, "Mode2Radio").IsChecked = true;
        Require(craft.Rules.PrimaryHitCount == 3 && craft.Rules.SecondaryHitCount == 3,
            "切回多通货仍保留本次页面隐藏的命中数量");
        Require(File.ReadAllBytes(rulesPath).SequenceEqual(beforeRules) &&
                File.ReadAllBytes(Path.Combine(storage.DataDir, "settings.json")).SequenceEqual(beforeSettings),
            "即时编辑不能擅自提前原规则/设置落盘时机");
        craft.OnDeactivate();
        var savedRules = storage.LoadRules()!;
        Require(savedRules["primary_hit_count"]!.GetValue<int>() == 3 &&
                storage.LoadSettings()["craft"]!["delay_ms"]!.GetValue<int>() == 79,
            "切页使用当前配置保存，无需回读Page");

        Find<Slider>(clickerPage, "IntervalSlider").Value = 73;
        Require(clicker.IntervalMs == 73, "连点滑条值必须即时进入配置");
        var row = (Grid)((Border)Find<StackPanel>(keyLoopPage, "SlotPanel").Children[0]).Child;
        var delay = row.Children.OfType<TextBox>().Single();
        delay.Text = "2.7";
        Require(keyLoop.Slots[0].DelaySeconds == 2.7, "未失焦的有效延时必须可供运行读取");
        delay.Text = "NaN";
        Require(keyLoop.Slots[0].DelaySeconds == 2.7, "非法编辑不应污染最近有效延时");
        delay.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Require(KeyLoopPage.TryParseDelay(delay.Text, out var restored) && restored == 2.7,
            "非法编辑提交后仍恢复有效值");

        WithIsolatedHost(host =>
        {
            host.Storage.SaveRules(JsonNode.Parse("""
                {"mode":2,"single_currency":"chaos","primary_hit_count":1,"secondary_hit_count":0,
                 "primary_affixes":["首帧原规则"],"secondary_affixes":[],"exclude_affixes":[]}
                """)!.AsObject());
            var tool = new CraftTool();
            tool.Initialize(host);
            try
            {
                var before = ReadFiles(host.Storage.DataDir);
                var page = (CraftPage)tool.CreatePage();
                Require(!page.IsLoaded, "首帧检查不能显示页面");
                Find<Slider>(page, "DelaySlider").Value = 99;
                tool.SaveAuxiliaryState();
                tool.OnShutdown();
                Require(tool.Rules.PrimaryAffixes.Single().Text == "首帧原规则" &&
                        SameFiles(before, ReadFiles(host.Storage.DataDir)),
                    "创建但未加载的页面不能覆盖原规则或触发关闭写入");
            }
            finally { tool.OnShutdown(); }
        });
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class
        => root.FindName(name) as T ?? throw new InvalidOperationException("找不到控件: " + name);

    public static void GoalGroupsSurviveToolStoragePresetAndLegacyEditing()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithIsolatedHost(host =>
                {
                    var initial = new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 1 };
                    initial.PrimaryAffixes.Add(new AffixRule { Text = "原主池" });
                    var goal = initial.CreateGoal();
                    goal.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m });
                    var alternative = new GoalGroup();
                    alternative.Properties.Add(new PropertyRequirement { Key = "rarity", Min = 90m });
                    initial.Map.Groups.Clear();
                    initial.Map.Groups.AddRange([goal.Groups[0], alternative]);
                    var json = CraftPreset.FromRules(initial).ToJson();
                    json["mode"] = 4;
                    host.Storage.SaveRules(json);
                    var tool = new CraftTool();
                    tool.Initialize(host);
                    try
                    {
                        Require(tool.Rules.Map.Groups.Count == 2 && tool.Rules.PrimaryAffixes.Single().Text == "原主池",
                            "LoadRules 分别载入装备字段与全部地图组");
                        tool.SavePreset("完整目标");
                        tool.Rules.PrimaryAffixes.Clear();
                        tool.Rules.PrimaryAffixes.Add(new AffixRule { Text = "旧编辑字段修改" });
                        tool.SaveRulesToStorage();
                        var saved = host.Storage.LoadRules()!;
                        Require(saved["primary_affixes"]![0]!.GetValue<string>() == "旧编辑字段修改" &&
                                saved["map"]!["goal_groups"]![0]!["primary_affixes"]![0]!.GetValue<string>() == "原主池" &&
                                saved["map"]!["goal_groups"]!.AsArray().Count == 2,
                            "保存装备编辑不改变地图第一组及其余组");
                        var preset = tool.LoadPreset("完整目标")!;
                        Require(tool.Rules.PrimaryAffixes.Single().Text == "旧编辑字段修改" && tool.Rules.Map.Groups.Count == 2,
                            "LoadPreset 只解析，不改当前规则");
                        preset.ApplyTo(tool.Rules, CraftMode.Harvest);
                        Require(tool.Rules.PrimaryAffixes.Single().Text == "原主池", "显式按装备模式应用预设");
                        tool.Rules.Map.Groups[1].Properties[0].Min = 1m;
                        Require(!preset.ToJson().ContainsKey("map") && preset.Map.Groups.Count == 1 &&
                                preset.Map.Groups[0].Properties.Count == 0, "装备预设不保存地图，独立默认空组不随地图编辑改变");
                        var reloaded = new CraftTool();
                        reloaded.Initialize(host);
                        try
                        {
                            Require(reloaded.Rules.Map.Groups[1].Properties[0].Min == 90m &&
                                    reloaded.Rules.PrimaryAffixes.Single().Text == "旧编辑字段修改", "完整规则重新加载保持");
                        }
                        finally { reloaded.OnShutdown(); }
                        host.Storage.SavePreset("旧单组", JsonNode.Parse("""
                            {"primary_affixes":["旧预设"],"primary_hit_count":1,"secondary_hit_count":0}
                            """)!.AsObject());
                        tool.LoadPreset("旧单组")!.ApplyTo(tool.Rules, CraftMode.Harvest);
                        Require(tool.Rules.Map.Groups.Count == 2 && tool.Rules.Map.Groups[1].Properties[0].Min == 1 &&
                                tool.Rules.PrimaryAffixes.Single().Text == "旧预设", "旧装备预设仅恢复装备，不改变地图");
                    }
                    finally { tool.OnShutdown(); }
                });
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(20)), "工具分组拷贝检查超时");
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    private static Dictionary<string, byte[]> ReadFiles(string path)
        => Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .ToDictionary(file => file, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static bool SameFiles(Dictionary<string, byte[]> left, Dictionary<string, byte[]> right)
        => left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out var bytes) && item.Value.SequenceEqual(bytes));

    public static void MapToolLoadsAndSavesStrategiesWithoutPage()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithIsolatedHost(host =>
                {
                    foreach (var grouped in new[] { false, true })
                    foreach (var mode in new JsonNode[] { JsonValue.Create("map")!, JsonValue.Create(5)! })
                    {
                        var json = JsonNode.Parse("""
                            {"primary_affixes":["无常"],"primary_hit_count":1,"map_strategy":"chaos_exalt"}
                            """)!.AsObject();
                        json["mode"] = mode.DeepClone();
                        if (grouped) json["goal_groups"] = JsonNode.Parse("""
                            [{"properties":[{"key":"quantity","min":40}]}]
                            """);
                        host.Storage.SaveRules(json);
                        var tool = new CraftTool();
                        tool.Initialize(host);
                        try
                        {
                            Require(tool.Rules.Mode == CraftMode.Map && tool.Rules.Map.Strategy == MapStrategy.ChaosExalt &&
                                    tool.Rules.PrimaryAffixes.Single().Text == "无常",
                                "不创建页面也能读取 map/5 与混沌策略，同时保留B2规则中的装备根字段");
                            tool.SavePreset("混沌地图");
                            tool.Rules.Map.Strategy = MapStrategy.AlchScourExalt;
                            tool.SaveRulesToStorage();
                            Require(host.Storage.LoadRules()!["map"]!["strategy"]!.GetValue<string>() == "alch_scour_exalt",
                                "保存规则必须写入当前地图策略");
                            var preset = tool.LoadPreset("混沌地图")!;
                            Require(tool.Rules.Map.Strategy == MapStrategy.AlchScourExalt, "读取预设不应用地图策略");
                            preset.ApplyTo(tool.Rules, CraftMode.Map);
                            Require(tool.Rules.Map.Strategy == MapStrategy.ChaosExalt, "显式应用地图策略");
                            host.Storage.SavePreset("旧地图", new JsonObject
                                { ["primary_affixes"] = new JsonArray("无常"), ["primary_hit_count"] = 1 });
                            tool.LoadPreset("旧地图")!.ApplyTo(tool.Rules, CraftMode.Map);
                            Require(tool.Rules.Map.Strategy == MapStrategy.ChaosExalt, "无地图段的旧预设保留当前策略");
                        }
                        finally { tool.OnShutdown(); }
                    }
                });
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(20)), "地图工具存储检查超时");
        if (failure is not null) throw new InvalidOperationException("地图工具存储检查失败", failure);
    }

    public static void MapDraftsSurviveAllSavePathsAndRestart()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithIsolatedHost(host =>
                {
                    var original = JsonNode.Parse("""
                        {"mode":5,"primary_affixes":["装备目标"],"primary_hit_count":1,
                         "goal_groups":[{"properties":[{"key":"quantity","min":40}]}]}
                        """)!.AsObject();
                    host.Storage.SaveRules(original);
                    host.Storage.SavePreset("地图草稿", original);
                    var tool = new CraftTool();
                    tool.Initialize(host);
                    try
                    {
                        tool.MarkEditorReady();
                        tool.Rules.Map.Groups.Add(new GoalGroup()); // 对应页面的「+ 组」，尚未填写。
                        foreach (var save in new Action[] { tool.SaveRulesToStorage, tool.OnDeactivate,
                                     tool.SaveAuxiliaryState, () => tool.SavePreset("地图草稿") })
                        {
                            save();
                            Require(host.Storage.LoadRules()!["map"]!["goal_groups"]!.AsArray().Count == 2 &&
                                    tool.LoadPreset("地图草稿")!.Map.Groups.Count >= 1,
                                "所有保存路径接受地图草稿");
                        }
                        var restarted = new CraftTool();
                        restarted.Initialize(host);
                        try
                        {
                            Require(restarted.Rules.Map.Groups.Count == 2 && restarted.Rules.Map.Groups[1].Properties.Count == 0 &&
                                    !restarted.Rules.Validate().Ok && restarted.Rules.Validate().Message.Contains("请先配置目标组", StringComparison.Ordinal),
                                "新工具读回空组，启动地图才提示目标未配置");
                            restarted.Rules.Mode = CraftMode.Single;
                            Require(restarted.Rules.Validate().Ok, "地图草稿不阻塞装备启动校验");
                        }
                        finally { restarted.OnShutdown(); }
                        tool.Rules.Map.Groups.RemoveAt(1);
                        tool.SaveRulesToStorage();
                        tool.SavePreset("地图草稿");
                        Require(host.Storage.LoadRules()!["map"]!["goal_groups"]!.AsArray().Count == 1,
                            "修正未完成组后可再次正常保存");
                    }
                    finally { tool.OnShutdown(); }
                });
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(20)), "地图草稿保存检查超时");
        if (failure is not null) throw new InvalidOperationException("地图草稿保存检查失败: " + failure, failure);
    }

    public static void CraftToolStartsWithCurrentSectionExaltAndGearBesideMapDraft()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithIsolatedHost(host =>
                {
                    var tool = new CraftTool();
                    tool.Initialize(host);
                    Require(tool.Engine!.Shutdown(TimeSpan.FromSeconds(5)), "替换空闲引擎前须关闭其线程");
                    var environment = new CraftTestEnvironment(host.Storage.DataDir);
                    var captured = new TaskCompletionSource<CraftRunRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var engine = new CraftEngine(environment, (run, _) =>
                    {
                        captured.TrySetResult(run.Request);
                        return Task.CompletedTask;
                    }, environment.ReleaseAllKeysAsync, token => Task.Delay(Timeout.Infinite, token));
                    engine.Stopped += _ => stopped.TrySetResult();
                    typeof(CraftTool).GetField("_engine", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(tool, engine);
                    try
                    {
                        tool.LoadSettings(System.Text.Json.JsonSerializer.SerializeToElement(new
                            { enabled = true, popup_enabled = false, sound_enabled = false }));
                        host.Foreground.TargetProcess = "stage1-fixture";
                        tool.Rules.PrimaryAffixes.Add(new AffixRule { Text = "装备目标" });
                        tool.Rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40 });
                        foreach (var key in Currency.All.Append(CraftSlot.Item)) tool.Coordinates[key] = new Point(10, 20);
                        foreach (var (mode, gearExalt, mapExalt) in new[]
                        {
                            (CraftMode.Map, false, true), (CraftMode.Map, true, false),
                            (CraftMode.AltAugRegal, true, false), (CraftMode.Single, false, true),
                        })
                        {
                            tool.Rules.Mode = mode; tool.UseExalt = gearExalt; tool.Rules.Map.UseExalt = mapExalt;
                            if (mode == CraftMode.Single) tool.Rules.Map.Groups.Clear();
                            captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            tool.Start();
                            var request = captured.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            Require(request.UseExalt == (mode == CraftMode.Map ? mapExalt : gearExalt), "实际启动请求使用当前段崇高开关");
                            if (mode == CraftMode.Single)
                                Require(request.Rules.Map.Groups.Count == 0 && request.Rules.Validate().Ok, "实际装备启动接受同存的空地图草稿");
                        }
                        Require(environment.Clicks.Count == 0 && environment.Selections.Count == 0, "用例只认领请求，不发送任何通货输入");
                    }
                    finally { tool.OnShutdown(); }
                });
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(30)), "工具按段启动检查超时");
        if (failure is not null) throw new InvalidOperationException("工具按段启动检查失败", failure);
    }

    private static void WithIsolatedHost(Action<ToolHost> check)
    {
        var root = Path.GetFullPath(AppContext.BaseDirectory);
        var directory = Path.Combine(root, "ui-architecture-" + Guid.NewGuid().ToString("N"));
        ToolHost? host = null;
        try
        {
            host = new ToolHost(new ToolRegistry(), new StorageService(directory));
            check(host);
        }
        finally
        {
            if (host is not null)
            {
                host.Hotkeys.UnregisterAll();
                host.Sound.Dispose();
                host.Notification.Dispose();
                host.Network.Dispose();
            }
            var full = Path.GetFullPath(directory);
            if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("验证目录越界");
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
