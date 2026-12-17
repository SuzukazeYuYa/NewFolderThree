using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class OrthosStrongMobTests
{
    public static void Run()
    {
        Assert(OrthosStrongMobPolicy.StrongMobMaxHpThreshold == 300_000,
            "The strong-monster threshold is the agreed 300000 HP.");
        Assert(OrthosStrongMobPolicy.EurekaOrthosDungeonId == 3, "The setting only governs Eureka Orthos.");

        // 設定關閉：任何怪都不受限。
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(false, 3, false, 1_000_000, false),
            "A disabled setting must never restrict a target.");
        Assert(!OrthosStrongMobPolicy.IsStrongMonster(false, 3, false, 1_000_000),
            "A disabled setting must not classify strong monsters.");

        // U 宮、非首領樓層、血量超過門檻、沒有仇恨：不選中、不攻擊、不挑釁。
        Assert(OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 300_001, false),
            "A strong monster without hate must be withheld.");
        Assert(OrthosStrongMobPolicy.IsStrongMonster(true, 3, false, 900_000),
            "A high-HP monster on a normal Orthos floor is strong.");

        // 已經有仇恨（自機或隊友）時照常處理。
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 300_001, true),
            "Existing hate lifts the restriction.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 9_000_000, true),
            "Any already-engaged strong monster stays attackable.");

        // 邊界：剛好等於門檻不算強力怪。
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 300_000, false),
            "Exactly the threshold is not a strong monster.");

        // 首領樓層與其他地宮不受影響。
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, true, 5_000_000, false),
            "Boss floors must never be filtered.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 1, false, 5_000_000, false),
            "Palace of the Dead must be unaffected.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 2, false, 5_000_000, false),
            "Heaven-on-High must be unaffected.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 4, false, 5_000_000, false),
            "Pilgrim's Traverse must be unaffected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
