using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    // 传送装置亮起且手头工作完成时，战斗中直接前往传送点（边走边打）。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PassageMoveInCombat { get; set; }

    // 在传送点等待换层时，辅助攻击攻击队友的怪物。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PassageAssistEngaged { get; set; }
}
