using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>偵測到指定技能讀條時自動停手。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoStopEnabled { get; set; }

    /// <summary>觸發停手的技能名稱，多個以逗號/頓號/分號/換行分隔。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoStopSkillNames { get; set; }

    /// <summary>停手期間要等它消失的 buff 名稱，多個以逗號/頓號/分號/換行分隔。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoStopBuffNames { get; set; }

    /// <summary>停手方式：0 取消目標，1 選中自己。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AutoStopTargetMode { get; set; }

    /// <summary>最長等待秒數，超過就恢復輸出，避免填錯名稱造成永久停手。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AutoStopMaxHoldSeconds { get; set; } = Core.AutoStopWatchdog.DefaultHoldSeconds;
}
