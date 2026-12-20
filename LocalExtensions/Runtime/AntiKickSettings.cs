using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    /// <summary>防止深宮無操作踢出：地宮內長時間無操作時輕按 Ctrl 嘗試防踢（不需啟動 FSD）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AntiKickEnabled { get; set; }
}
