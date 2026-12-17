using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class FarmingEntryPolicyTests
{
    public static void Run()
    {
        var inDuty = new FarmingEntryFacts(Ready: true, InDuty: true, DungeonId: 1, Floor: 53);

        // 隊員跟隨隊長：本機沒有自己的存檔槽位（-1）也能接管現場副本。
        var member = FarmingEntryPolicy.Decide(inDuty, 1, 51, -1, allowUnknownSource: true);
        Assert(member.Action == FarmingEntryAction.Attach,
            "A party member attaches to the live duty without an owned save slot.");

        // 沒有這個放行時仍照原本判死，避免隊長或單人誤接別人的存檔。
        var strict = FarmingEntryPolicy.Decide(inDuty, 1, 51, -1);
        Assert(strict.Action == FarmingEntryAction.Conflict,
            "Without the allowance an unknown source still conflicts.");
        Assert(strict.Reason.Contains("來源槽位"), "The conflict keeps the original reason text.");

        // 槽位本身仍要合法：越界值放行也不能接。
        Assert(FarmingEntryPolicy.Decide(inDuty, 1, 51, 2, allowUnknownSource: true).Action == FarmingEntryAction.Conflict,
            "An out-of-range slot index still conflicts.");

        // 地宮與層段不符時，放行與否都不接管。
        Assert(FarmingEntryPolicy.Decide(inDuty, 2, 51, -1, allowUnknownSource: true).Action == FarmingEntryAction.Conflict,
            "A different dungeon still conflicts.");
        var outsideBlock = new FarmingEntryFacts(Ready: true, InDuty: true, DungeonId: 1, Floor: 61);
        Assert(FarmingEntryPolicy.Decide(outsideBlock, 1, 51, -1, allowUnknownSource: true).Action == FarmingEntryAction.Conflict,
            "A floor outside the ten-floor block still conflicts.");

        // 正常有槽位時行為不變。
        Assert(FarmingEntryPolicy.Decide(inDuty, 1, 51, 0).Action == FarmingEntryAction.Attach,
            "A known slot attaches as before.");
        Assert(FarmingEntryPolicy.Decide(inDuty, 1, 51, 1, allowUnknownSource: true).Action == FarmingEntryAction.Attach,
            "The allowance does not disturb a known slot.");

        // 副本外仍然是由入口入場，不受放行影響。
        var outside = new FarmingEntryFacts(Ready: true, InDuty: false, DungeonId: 0, Floor: 0);
        Assert(FarmingEntryPolicy.Decide(outside, 1, 51, -1, allowUnknownSource: true).Action == FarmingEntryAction.Enter,
            "Outside the duty the member still goes through the entrance.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
