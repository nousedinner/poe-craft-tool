using System.Text.Json.Nodes;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static partial class ItemParsingChecks
{
    public static void GoalStorageChecksTheSelectedMode(string directory)
    {
        var storage = new StorageService(directory);
        var path = Path.Combine(directory, "rules.json");
        var properties = """[{"properties":[{"key":"quantity","min":40}]}]""";
        var tooMany = """[{"primary_affixes":["甲","乙","丙","丁"],"primary_hit_count":4}]""";
        foreach (var (mode, groups) in new[]
                 { ("1", properties), ("\"single\"", properties), ("2", tooMany), ("\"alt_aug\"", tooMany),
                   ("3", tooMany), ("\"alt_aug_regal\"", tooMany) })
        {
            var json = JsonNode.Parse("{\"mode\":" + mode + ",\"goal_groups\":" + groups + "}")!.AsObject();
            File.WriteAllText(path, json.ToJsonString());
            var loaded = storage.LoadRules()!;
            var rules = new CraftRules { Mode = mode.Contains("single", StringComparison.Ordinal) || mode == "1"
                ? CraftMode.Single : mode.Contains("regal", StringComparison.Ordinal) || mode == "3" ? CraftMode.AltAugRegal : CraftMode.AltAug };
            CraftPreset.FromJson(loaded).ApplyGearTo(rules);
            Require(!rules.Validate().Ok, "结构合法的旧装备文件可迁移，模式语义错误留到启动校验");
            Require(rules.Map.Groups.Count == 1 && rules.Map.Groups[0].Properties.Count == 0,
                "旧装备分组不进入地图默认组");
        }
        var draft = JsonNode.Parse("""
            {"mode":2,"primary_hit_count":-1,"map":{"goal_groups":[
              {"properties":[{"key":"quantity","min":50,"max":40}]}]}}
            """)!.AsObject();
        storage.SaveRules(draft);
        storage.SavePreset("未完成", draft);
        Require(JsonNode.DeepEquals(storage.LoadRules(), draft) && JsonNode.DeepEquals(storage.LoadPreset("未完成"), draft),
            "负数量与倒置范围是启动语义错误，存储不拒绝整份草稿");
    }

    public static void GoalStorageRejectsMalformedGroupsAndKeepsLegacyDrafts(string directory)
    {
        var storage = new StorageService(directory);
        var path = Path.Combine(directory, "rules.json");
        var legacy = JsonNode.Parse("""
            {"mode":4,"primary_affixes":[],"primary_hit_count":0,"secondary_affixes":[],"secondary_hit_count":0}
            """)!.AsObject();
        storage.SaveRules(legacy);
        Require(storage.LoadRules() is not null, "旧格式未配置规则仍可读取");
        var draft = CraftPreset.FromRules(new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 0 }).ToJson();
        Require(!draft.ContainsKey("goal_groups") && draft["map"]!["goal_groups"]!.AsArray().Count == 1,
            "装备与地图草稿显式保留各自段，不退化成旧根级分组");
        var invalid = new[]
        {
            "null", "{}", "[null]", "[{\"properties\":null}]",
            """[{"properties":[{"key":"tier","min":1}]}]""",
            """[{"properties":[{"key":"rarity","min":"90"}]}]""",
            """[{"properties":[{"key":"rarity","min":1e100}]}]""",
            """[{"properties":[{"key":"rarity","min":1,"unknown":2}]}]""",
            """[{"primary_affixes":[null],"primary_hit_count":1}]""",
            """[{"primary_affixes":"生命","primary_hit_count":1}]""",
            """[{"primary_hit_count":0.5}]""", """[{"unknown":1}]""",
        };
        foreach (var groups in invalid)
        foreach (var nested in new[] { false, true })
        {
            var data = JsonNode.Parse(nested ? "{\"mode\":5,\"map\":{\"goal_groups\":" + groups + "}}"
                : "{\"mode\":2,\"goal_groups\":" + groups + "}")!.AsObject();
            File.WriteAllText(path, data.ToJsonString());
            try { storage.LoadRules(); throw new InvalidOperationException($"非法结构被接受：{groups}"); }
            catch (StorageException error) { Equal(StorageFailureKind.InvalidData, error.Kind, "类型/未知属性/字段错误仍拒绝读取"); }
            Require(JsonNode.DeepEquals(data, JsonNode.Parse(File.ReadAllText(path))), "读取失败不能覆盖原规则");
        }
        foreach (var groups in new[] { "[]", "[{}]", "[{},{}]",
            """[{"properties":[{"key":"rarity"}]}]""",
            """[{"primary_affixes":["生命"],"primary_hit_count":2}]""",
            """[{"primary_affixes":["生命"],"primary_hit_count":-1}]""",
            """[{"primary_affixes":["生命"," 生命 "],"primary_hit_count":1}]""" })
        {
            File.WriteAllText(path, legacy.ToJsonString());
            var data = JsonNode.Parse("{\"mode\":5,\"map\":{\"goal_groups\":" + groups + "}}")!.AsObject();
            storage.SaveRules(data);
            storage.SavePreset("地图草稿", data);
            var restored = CraftPreset.FromJson(storage.LoadRules()!);
            Require(JsonNode.DeepEquals(storage.LoadPreset("地图草稿"), data), "空组及未完成地图语义允许存取");
            var rules = new CraftRules { Mode = CraftMode.Map };
            restored.ApplyMapTo(rules);
            Require(!rules.Validate().Ok, "未完成的地图只在启动时拒绝");
        }
        File.WriteAllText(path, legacy.ToJsonString());
        var valid = JsonNode.Parse("""
            {"mode":5,"map":{"goal_groups":[
              {"properties":[{"key":"more_currency","min":90,"max":null}]},
              {"primary_affixes":["生命"],"primary_hit_count":1}
            ],"exclude_affixes":["反射"]}}
            """)!.AsObject();
        storage.SaveRules(valid);
        storage.SavePreset("分组", valid);
        Require(CraftPreset.FromJson(storage.LoadRules()!).Map.Groups.Count == 2 &&
                CraftPreset.FromJson(storage.LoadPreset("分组")!).Map.Groups.Count == 2, "规则和预设完整保留多组");
    }
}
