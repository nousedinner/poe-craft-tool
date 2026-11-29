namespace ShiKe.Tools.Craft;

/// <summary>地图独立编辑配置；允许存草稿，启动时才校验目标是否完整。</summary>
public sealed class MapConfig
{
    public MapStrategy Strategy { get; set; } = MapStrategy.AlchScourExalt;
    public bool UseExalt { get; set; }
    public List<GoalGroup> Groups { get; } = [];
    public List<AffixRule> ExcludeAffixes { get; } = [];

    public MapConfig CreateSnapshot()
    {
        var copy = new MapConfig { Strategy = Strategy, UseExalt = UseExalt };
        copy.Groups.AddRange(Groups.Select(group => group.CreateSnapshot()));
        copy.ExcludeAffixes.AddRange(ExcludeAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        return copy;
    }

    public CraftGoal CreateGoal()
    {
        var goal = new CraftGoal();
        goal.Groups.AddRange(Groups.Select(group => group.CreateSnapshot()));
        goal.ExcludeAffixes.AddRange(ExcludeAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        return goal;
    }

    public (bool Ok, string Message) Validate()
    {
        if (!Enum.IsDefined(Strategy)) return (false, "地图策略无法识别。请重新选择地图策略。");
        if (Groups.Count == 0 || Groups.Any(group => group.Properties.Count == 0 &&
                group.RequiredPrimaryHits == 0 && group.RequiredSecondaryHits == 0))
            return (false, "请先配置目标组：每组至少需要一个属性或词缀条件。");
        return CreateGoal().Validate();
    }
}
