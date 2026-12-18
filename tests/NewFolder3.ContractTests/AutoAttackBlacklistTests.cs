using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class AutoAttackBlacklistTests
{
    public static void Run()
    {
        // 關閉時完全不限制。
        Assert(!AutoAttackBlacklistPolicy.BlocksVoluntaryAttack(false, false, true, false),
            "A disabled blacklist must never restrict a target.");

        // 名單內、沒有仇恨：不主動打。
        Assert(AutoAttackBlacklistPolicy.BlocksVoluntaryAttack(true, false, true, false),
            "A listed monster without hate must be withheld.");

        // 名單外：照常打。
        Assert(!AutoAttackBlacklistPolicy.BlocksVoluntaryAttack(true, false, false, false),
            "An unlisted monster is unaffected.");

        // 被打了要還手。
        Assert(!AutoAttackBlacklistPolicy.BlocksVoluntaryAttack(true, false, true, true),
            "Existing hate must lift the blacklist so the bot fights back.");

        // 首領樓層例外，避免擋掉必打目標卡住整層。
        Assert(!AutoAttackBlacklistPolicy.BlocksVoluntaryAttack(true, true, true, false),
            "Boss floors must never be blocked by the blacklist.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
