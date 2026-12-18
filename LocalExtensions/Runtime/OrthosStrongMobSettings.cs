using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>U 宮：不主動攻擊血量超過門檻的強力怪，除非牠已經有仇恨。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OrthosSkipStrongMonsters { get; set; }

    /// <summary>強大怪血量門檻，超過才算；0 表示沿用預設值。供後續樓層出現高血量一般小怪時調整。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint OrthosStrongMobMaxHp { get; set; } = Core.OrthosStrongMobPolicy.DefaultStrongMobMaxHpThreshold;
}
