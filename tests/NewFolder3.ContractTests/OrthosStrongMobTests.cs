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

        // 門檻可調：抬高之後同一隻怪回到一般怪處理，降低則提早攔下。
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 400_000, false, 500_000),
            "A raised threshold must let an ordinary high-HP monster through.");
        Assert(OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 400_000, false, 100_000),
            "A lowered threshold must withhold the same monster.");
        Assert(OrthosStrongMobPolicy.NormalizeMaxHp(0) == OrthosStrongMobPolicy.DefaultStrongMobMaxHpThreshold,
            "An unset threshold falls back to the default.");
        Assert(OrthosStrongMobPolicy.NormalizeMaxHp(1) == OrthosStrongMobPolicy.MinStrongMobMaxHpThreshold,
            "A tiny threshold is clamped to the allowed minimum.");

        // 血量還沒讀到（MaxHp 為 0）：未知，延後決策而不是放行。
        Assert(OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, false, 0, false),
            "An unknown max HP must defer the decision instead of treating it as ordinary.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(false, 3, false, 0, false),
            "Unknown max HP handling is also governed by the setting.");
        Assert(!OrthosStrongMobPolicy.BlocksVoluntaryAttack(true, 3, true, 0, false),
            "Boss floors never defer on unknown max HP.");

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
