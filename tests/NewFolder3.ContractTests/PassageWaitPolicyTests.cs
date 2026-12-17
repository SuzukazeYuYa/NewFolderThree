using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class PassageWaitPolicyTests
{
    public static void Run()
    {
        // 單人（未組隊時 PartyList 長度為 0/1）：八秒未轉層視為踩空。
        Assert(!PassageWaitPolicy.WaitsForParty(0) && !PassageWaitPolicy.WaitsForParty(1),
            "Solo or ungrouped runs must never wait for a party.");
        Assert(PassageWaitPolicy.WaitsForParty(2) && PassageWaitPolicy.WaitsForParty(8),
            "Two or more members must be treated as a party wait.");
        Assert(!PassageWaitPolicy.TransferTimedOut(1, 0f), "Solo does not fail before the budget.");
        Assert(!PassageWaitPolicy.TransferTimedOut(1, 7.99f), "Solo keeps the eight-second budget.");
        Assert(PassageWaitPolicy.TransferTimedOut(1, 8f), "Solo still fails the passage after eight seconds.");
        Assert(PassageWaitPolicy.TransferTimedOut(0, 60f), "An unreadable party list counts as solo.");

        // 多人組隊：轉層等待沒有上限，直到樓層重建或燈籠消失。
        Assert(!PassageWaitPolicy.TransferTimedOut(2, 8f), "A party must not fail at eight seconds.");
        Assert(!PassageWaitPolicy.TransferTimedOut(4, 600f), "A party waits for stragglers.");
        Assert(!PassageWaitPolicy.TransferTimedOut(8, 86_400f), "Party waiting has no upper bound.");
        Assert(!PassageWaitPolicy.TransferTimedOut(2, float.MaxValue), "Party waiting ignores the clock entirely.");

        // 燈籠消失與物件觀測失敗的判定不受組隊影響。
        Assert(!PassageWaitPolicy.BeaconMissingTimedOut(7.99f) && PassageWaitPolicy.BeaconMissingTimedOut(8f),
            "A vanished beacon is still reported after eight seconds.");
        Assert(!PassageWaitPolicy.ObservationTimedOut(29.9f) && PassageWaitPolicy.ObservationTimedOut(30f),
            "A broken observation is still reported after thirty seconds.");

        // 常數與上游單人預算一致。
        Assert(PassageWaitPolicy.SoloTransferWaitSeconds == 8f && PassageWaitPolicy.ObservationWaitSeconds == 30f,
            "The solo transfer budget and the observation budget must keep their upstream values.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
