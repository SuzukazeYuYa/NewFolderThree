namespace DeepDungeon.Fsd.Runtime;

public sealed partial class FarmingSettings
{
    // 朝圣交错路：距离目标层数不超过持有杜松香·宿命数量时，每层使用一次，避免通关时浪费。
    public bool PtPoisonfruitNoWaste { get; set; } = true;

    // 朝圣交错路：普通层进入后只要持有可用杜松香·敏慧就立即使用，不等旧条件。
    public bool PtMazerootDirectUse { get; set; }
}
