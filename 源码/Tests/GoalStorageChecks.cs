using System.Text.Json.Nodes;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static partial class ItemParsingChecks
{
    public static void GoalStorageRejectsMalformedGroupsAndKeepsLegacyDrafts(string directory)
    {
        var storage = new StorageService(directory);
        var path = Path.Combine(directory, "rules.json");
        var legacy = JsonNode.Parse("""
            {"mode":4,"primary_affixes":[],"primary_hit_count":0,"secondary_affixes":[],"secondary_hit_count":0}
            """)!.AsObject();
        storage.SaveRules(legacy);
        Require(storage.LoadRules() is not null, "旧格式未配置规则仍可读取");
        var emptyRules = new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 0, SecondaryHitCount = 0 };
        var draft = CraftPreset.FromRules(emptyRules).ToJson();
        Require(!draft.ContainsKey("goal_groups"), "编辑中的空旧规则沿用旧字段，不能写非法空目标组");
        var invalid = new[]
        {
            "null", "{}", "[]", "[null]", "[{}]",
            "[{\"properties\":null}]",
            "[{\"properties\":[{\"key\":\"tier\",\"min\":1}]}]",
            "[{\"properties\":[{\"key\":\"rarity\",\"min\":2,\"max\":1}]}]",
            "[{\"properties\":[{\"key\":\"rarity\",\"min\":\"90\"}]}]",
            "[{\"properties\":[{\"key\":\"rarity\"}]}]",
            "[{\"properties\":[{\"key\":\"rarity\",\"min\":1e100}]}]",
            "[{\"primary_affixes\":[null],\"primary_hit_count\":1}]",
            "[{\"primary_affixes\":\"生命\",\"primary_hit_count\":1}]",
            "[{\"primary_affixes\":[\"生命\"],\"primary_hit_count\":-1}]",
            "[{\"primary_affixes\":[\"生命\"],\"primary_hit_count\":2}]",
            "[{\"primary_affixes\":[\"生命\",\" 生命 \"],\"primary_hit_count\":1}]",
            "[{\"primary_affixes\":[\"生命\"],\"secondary_affixes\":[\"生命\"],\"primary_hit_count\":1}]",
            "[{\"primary_affixes\":[\"反射\"],\"primary_hit_count\":1}]",
        };
        foreach (var groups in invalid)
        {
            var data = JsonNode.Parse("{\"mode\":4,\"exclude_affixes\":[\"反射\"],\"goal_groups\":" + groups + "}")!.AsObject();
            File.WriteAllText(path, data.ToJsonString());
            try { storage.LoadRules(); throw new InvalidOperationException($"非法组被接受：{groups}"); }
            catch (StorageException error) { Equal(StorageFailureKind.InvalidData, error.Kind, "坏新字段必须拒绝读取"); }
            Require(JsonNode.DeepEquals(data, JsonNode.Parse(File.ReadAllText(path))), "读取失败不能覆盖原规则");
        }
        var valid = JsonNode.Parse("""
            {"mode":4,"goal_groups":[
              {"properties":[{"key":"more_currency","min":90,"max":null}]},
              {"primary_affixes":["生命"],"primary_hit_count":1}
            ],"exclude_affixes":["反射"]}
            """)!.AsObject();
        File.WriteAllText(path, legacy.ToJsonString());
        storage.SaveRules(valid);
        Require(CraftPreset.FromJson(storage.LoadRules()!).GoalGroups.Count == 2, "属性-only 组与跨组 OR 能读取");
        storage.SavePreset("分组", valid);
        Require(CraftPreset.FromJson(storage.LoadPreset("分组")!).GoalGroups.Count == 2, "预设共用同一严格校验");
    }
}
