using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

/// <summary>一條「技能 → buff」規則：偵測到 Skill 讀條就停手，等 Buff 消失才恢復。</summary>
public sealed class AutoStopRule
{
    public string Skill { get; set; } = string.Empty;
    public string Buff { get; set; } = string.Empty;
}

public sealed partial class FarmingSettings
{
    /// <summary>偵測到指定技能讀條時自動停手。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoStopEnabled { get; set; }

    /// <summary>停手規則清單，每條各自對應一個技能與一個（或一組）buff。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AutoStopRule>? AutoStopRules { get; set; }

    /// <summary>停手方式：0 取消目標，1 選中自己。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AutoStopTargetMode { get; set; }

    /// <summary>最長等待秒數，超過就恢復輸出，避免填錯名稱造成永久停手。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AutoStopMaxHoldSeconds { get; set; } = Core.AutoStopRuleTracker.DefaultHoldSeconds;
}
