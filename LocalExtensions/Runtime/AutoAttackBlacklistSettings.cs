using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>啟用怪物黑名單：名單內的怪沒有仇恨時不主動攻擊。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoAttackBlacklistEnabled { get; set; }

    /// <summary>黑名單怪物名稱，多個以逗號/頓號/分號/換行分隔。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoAttackBlacklistNames { get; set; }
}
