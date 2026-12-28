namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    // 朝圣交错路：距离目标层数不超过持有杜松香·宿命数量时，每层使用一次，避免通关时浪费。
    public bool PtPoisonfruitNoWaste { get; set; } = true;
}
