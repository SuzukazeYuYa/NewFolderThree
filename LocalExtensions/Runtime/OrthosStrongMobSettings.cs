using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>U 宮：不主動攻擊血量超過門檻的強力怪，除非牠已經有仇恨。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OrthosSkipStrongMonsters { get; set; }
}
