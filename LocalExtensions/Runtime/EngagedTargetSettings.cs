using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>優先選中隊友已經開怪的目標，而不是另外拉一隻新的。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreferEngagedTargets { get; set; }
}
