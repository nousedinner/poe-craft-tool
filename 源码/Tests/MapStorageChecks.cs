using System.Text.Json.Nodes;
using System.Windows;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static class MapStorageChecks
{
    public static void MapCoordinatesNameEachMissingSlot()
    {
        var rules = new CraftRules { Mode = CraftMode.Map };
        var coordinates = new[] { CraftSlot.Item, Currency.Alchemy, Currency.Scouring, Currency.Chaos, Currency.Exalted }
            .ToDictionary(key => key, _ => new Point(10, 20));
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        foreach (var slot in coordinates.Keys)
        foreach (var absent in new[] { false, true })
        {
            rules.Map.Strategy = strategy;
            var missing = new Dictionary<string, Point>(coordinates);
            if (absent) missing.Remove(slot); else missing[slot] = new(0, 0);
            var unused = strategy == MapStrategy.ChaosExalt ? Currency.Scouring : Currency.Chaos;
            var expected = slot == unused ? null : slot == CraftSlot.Item ? "装备位置" : Currency.Label(slot);
            Require(CraftEngine.CheckCoordinates(rules, missing, false, true) == expected, "地图缺哪个坐标就报哪个");
            Require(CraftEngine.CheckCoordinates(rules, missing, false, false) ==
                    (slot == Currency.Exalted ? null : expected), "不启用崇高时只免除崇高坐标");
        }
    }

    public static void MapCoordinatesRequireOnlyStrategyCurrencies()
    {
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        foreach (var useExalt in new[] { false, true })
        {
            var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = strategy } };
            var rollback = strategy == MapStrategy.ChaosExalt ? Currency.Chaos : Currency.Scouring;
            var coordinates = new[] { CraftSlot.Item, Currency.Alchemy, rollback }
                .ToDictionary(key => key, _ => new Point(-10, 20));
            if (useExalt) coordinates[Currency.Exalted] = new(30, -40);
            Require(CraftEngine.CheckCoordinates(rules, coordinates, false, useExalt) is null,
                "仅录制当前策略坐标即可启动，允许负坐标");
            coordinates.Remove(Currency.Alchemy);
            Require(CraftEngine.CheckCoordinates(rules, coordinates, false, useExalt) == "点金石",
                "混沌策略也必须准备点金坐标供普通地图升稀有");
        }
    }

    public static void MapModeAndStrategyRoundTripThroughStorage(string directory)
    {
        var storage = new StorageService(directory);
        foreach (var mode in new JsonNode[] { JsonValue.Create(5)!, JsonValue.Create("map")! })
        foreach (var strategy in new[] { "alch_scour_exalt", "chaos_exalt" })
        {
            var json = JsonNode.Parse("""
                {"goal_groups":[{"properties":[{"key":"quantity","min":40}]}]}
                """)!.AsObject();
            json["mode"] = mode.DeepClone();
            json["map_strategy"] = strategy;
            storage.SaveRules(json);
            Require(JsonNode.DeepEquals(storage.LoadRules(), json), "模式5和map及两种策略必须完整往返");
            storage.SavePreset("地图", json);
            Require(JsonNode.DeepEquals(storage.LoadPreset("地图"), json), "预设沿用相同的模式/策略校验");
        }
        storage.SaveRules(new JsonObject { ["mode"] = "map" });
        Require(CraftPreset.FromJson(storage.LoadRules()!).Map.Strategy == MapStrategy.AlchScourExalt,
            "旧规则缺 map_strategy 合法且默认点金");
        for (var mode = 1; mode <= 4; mode++)
        {
            storage.SaveRules(new JsonObject { ["mode"] = mode });
            Require(storage.LoadRules()!["mode"]!.GetValue<int>() == mode, "旧模式仍合法");
        }
        foreach (var min in new[] { decimal.MinValue, 40.25m })
        {
            var rules = new CraftRules { Mode = CraftMode.Map };
            var group = new GoalGroup();
            group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = min, Max = 50.5m });
            rules.Map.Groups.Clear();
            rules.Map.Groups.Add(group);
            var json = CraftPreset.FromRules(rules).ToJson();
            json["mode"] = 5;
            storage.SaveRules(json);
            storage.SavePreset("地图", json);
            foreach (var loaded in new[] { storage.LoadRules()!, storage.LoadPreset("地图")! })
            {
                var property = loaded["map"]!["goal_groups"]![0]!["properties"]![0]!.AsObject();
                Require(property.ContainsKey("min") && (min == decimal.MinValue ? property["min"] is null :
                        property["min"]!.GetValueKind() == System.Text.Json.JsonValueKind.Number && property["min"]!.GetValue<decimal>() == min),
                    "规则文件和预设的空下限为JSON null，有下限为数字");
                Require(CraftPreset.FromJson(loaded).Map.Groups[0].Properties[0].Min == min, "空下限和数字下限读回一致");
            }
            json["map"]!["goal_groups"]![0]!["properties"]![0]!["min"] = decimal.MinValue;
            storage.SaveRules(json);
            storage.SavePreset("地图", json);
            foreach (var loaded in new[] { storage.LoadRules()!, storage.LoadPreset("地图")! })
                Require(CraftPreset.FromJson(loaded).Map.Groups[0].Properties[0].Min == decimal.MinValue,
                    "旧规则文件和预设中的decimal最小值仍可读");
        }
    }

    public static void MapStorageRejectsInvalidFieldsWithoutOverwriting(string directory)
    {
        var storage = new StorageService(directory);
        var rulesPath = Path.Combine(directory, "rules.json");
        var presetPath = Path.Combine(directory, "presets", "地图.json");
        storage.SavePreset("地图", new JsonObject());
        foreach (var invalid in new[] { "null", "5", "true", "{}", "[]", "\"unknown\"", "\"\"" })
        foreach (var grouped in new[] { false, true })
        {
            var json = JsonNode.Parse("{\"mode\":\"map\",\"map_strategy\":" + invalid + "}")!.AsObject();
            if (grouped) json["goal_groups"] = JsonNode.Parse("[{\"properties\":[{\"key\":\"quantity\",\"min\":40}]}]");
            foreach (var path in new[] { rulesPath, presetPath })
            {
                File.WriteAllText(path, json.ToJsonString());
                try { if (path == rulesPath) storage.LoadRules(); else storage.LoadPreset("地图"); }
                catch (StorageException error) when (error.Kind == StorageFailureKind.InvalidData)
                {
                    Require(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(path)), json), "拒绝读取时保护原件");
                    continue;
                }
                throw new InvalidOperationException("坏策略必须拒绝读取：" + invalid);
            }
        }
        foreach (var mode in new JsonNode[] { JsonValue.Create(0)!, JsonValue.Create(6)!, JsonValue.Create("maps")! })
        {
            File.WriteAllText(rulesPath, new JsonObject { ["mode"] = mode.DeepClone() }.ToJsonString());
            try { storage.LoadRules(); }
            catch (StorageException error) when (error.Kind == StorageFailureKind.InvalidData) { continue; }
            throw new InvalidOperationException("未知模式必须拒绝读取");
        }
        foreach (var map in new[] { "null", "[]", "true", "3", "\"map\"",
            """{"strategy":null}""", """{"strategy":"unknown"}""", """{"use_exalt":1}""",
            """{"use_exalt":"true"}""", """{"exclude_affixes":[null]}""", """{"unknown":1}""" })
        {
            var json = JsonNode.Parse("{\"map\":" + map + "}")!.AsObject();
            foreach (var path in new[] { rulesPath, presetPath })
            {
                File.WriteAllText(path, json.ToJsonString());
                try { if (path == rulesPath) storage.LoadRules(); else storage.LoadPreset("地图"); }
                catch (StorageException error) when (error.Kind == StorageFailureKind.InvalidData)
                {
                    Require(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(path)), json), "坏map段拒绝时保留原件");
                    continue;
                }
                throw new InvalidOperationException("坏map段必须拒绝读取：" + map);
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
