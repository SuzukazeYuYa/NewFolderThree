using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class PartyEntryWaitPolicyTests
{
    public static void Run()
    {
        // 單人：本機自己做存檔操作也送出入場申請。
        Assert(PartyEntryWaitPolicy.StartsDuty(1, false), "A solo player starts the duty itself.");
        Assert(!PartyEntryWaitPolicy.WaitsForLeader(1, false), "A solo player never waits for a leader.");
        Assert(PartyEntryWaitPolicy.WaitingStatus(1, false).Length == 0,
            "Solo entry keeps the original status text.");

        // 多人隊長：送出入場申請，等待隊員準備。
        Assert(PartyEntryWaitPolicy.StartsDuty(4, true), "The party leader starts the duty.");
        Assert(PartyEntryWaitPolicy.WaitingStatus(4, true) == PartyEntryWaitPolicy.LeaderWaitingStatus,
            "The leader reports waiting for party members.");

        // 多人隊員：只做存檔操作，等隊長參加任務。
        Assert(!PartyEntryWaitPolicy.StartsDuty(4, false), "A party member never starts the duty.");
        Assert(PartyEntryWaitPolicy.WaitingStatus(4, false) == "等待隊長參加任務。",
            "A party member reports waiting for the leader.");

        // 隊長被否決時重試，隊員與單人不重試，入場後也不重試。
        Assert(PartyEntryWaitPolicy.RetriesRejectedCommence(4, true, false), "The leader retries a rejected apply.");
        Assert(!PartyEntryWaitPolicy.RetriesRejectedCommence(4, false, false), "A member never retries an apply.");
        Assert(!PartyEntryWaitPolicy.RetriesRejectedCommence(1, true, false), "Solo entry keeps the original behaviour.");
        Assert(!PartyEntryWaitPolicy.RetriesRejectedCommence(4, true, true), "Inside the duty nothing is retried.");

        // 入場策略：多人隊員在任務確認視窗不送出入場，只顯示等待隊長。
        var memberConfirm = Facts(EntryUiKind.DutyConfirmation, sourceSelected: true,
            queuePending: true, queueMatches: true, solo: false, startsDuty: false);
        var memberDecision = EntryUiPolicy.Decide(memberConfirm, 1, 51, true);
        Assert(memberDecision.Action == EntryAction.Wait,
            "A party member must not press the final entry button.");
        Assert(memberDecision.Reason == PartyEntryWaitPolicy.MemberWaitingStatus,
            "A party member is told to wait for the leader.");

        // 隊長在同一視窗照舊送出入場。
        var leaderConfirm = memberConfirm with { StartsDuty = true };
        Assert(EntryUiPolicy.Decide(leaderConfirm, 1, 51, true).Action == EntryAction.Commence,
            "The party leader still confirms the entry.");
        var soloConfirm = memberConfirm with { SoloParty = true, StartsDuty = true };
        Assert(EntryUiPolicy.Decide(soloConfirm, 1, 51, true).Action == EntryAction.Commence,
            "Solo entry is unchanged.");

        // 隊員確認完存檔後不再重複開入口對話。
        var memberIdle = Facts(EntryUiKind.None, sourceSelected: true, solo: false, startsDuty: false);
        Assert(EntryUiPolicy.Decide(memberIdle, 1, 51, true).Action == EntryAction.Wait,
            "A party member who confirmed a save idles instead of reopening the NPC.");
        var memberStart = Facts(EntryUiKind.None, sourceSelected: false, solo: false, startsDuty: false);
        Assert(EntryUiPolicy.Decide(memberStart, 1, 51, true).Action == EntryAction.InteractNpc,
            "A party member still opens the entrance NPC before the save is confirmed.");
        var soloIdle = Facts(EntryUiKind.None, sourceSelected: true, solo: true, startsDuty: true);
        Assert(EntryUiPolicy.Decide(soloIdle, 1, 51, true).Action == EntryAction.InteractNpc,
            "Solo entry still walks back to the entrance NPC.");
    }

    private static EntryFacts Facts(EntryUiKind ui, bool sourceSelected = false, bool queuePending = false,
        bool queueMatches = false, bool solo = true, bool startsDuty = true) =>
        new(false, false, 1, 51, ui, sourceSelected, queuePending, queueMatches, solo, startsDuty);

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
