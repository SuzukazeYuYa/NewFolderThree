namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 多人組隊時的入場分工：只有隊長送出最後的入場申請（參加入場任務），
/// 隊員只做存檔確認與清理，然後原地等隊長帶隊。
/// 單人照舊：本機既做存檔操作也送出申請。
/// </summary>
public static class PartyEntryWaitPolicy
{
    public const string MemberWaitingStatus = "等待队长参加任务。";
    public const string LeaderWaitingStatus = "等待队员准备完毕。";

    /// <summary>多人且不是隊長：不送出入場申請。</summary>
    public static bool WaitsForLeader(int partyMembers, bool selfIsLeader) => partyMembers > 1 && !selfIsLeader;

    /// <summary>本機是否負責送出最後的入場申請。</summary>
    public static bool StartsDuty(int partyMembers, bool selfIsLeader) => !WaitsForLeader(partyMembers, selfIsLeader);

    /// <summary>多人入場時等待中的文案；單人不需要這層文案，回傳空字串。</summary>
    public static string WaitingStatus(int partyMembers, bool selfIsLeader) =>
        WaitsForLeader(partyMembers, selfIsLeader) ? MemberWaitingStatus
        : partyMembers > 1 ? LeaderWaitingStatus : "";

    /// <summary>
    /// 隊長的入場申請被遊戲否決（隊員尚未準備好或不符合條件）時，是否要繼續重複
    /// 確認存檔、清理存檔等原始操作，而不是把整個任務判成錯誤停住。
    /// </summary>
    public static bool RetriesRejectedCommence(int partyMembers, bool selfIsLeader, bool inDuty) =>
        partyMembers > 1 && selfIsLeader && !inDuty;

    /// <summary>多人、本機是隊長、且設定的等待秒數大於 0 時，出發前先原地等隊友。</summary>
    public static bool HoldsBeforeDeparture(int partyMembers, bool selfIsLeader, int waitSeconds) =>
        partyMembers > 1 && selfIsLeader && waitSeconds > 0;

    /// <summary>等待隊友準備時的倒數文案。</summary>
    public static string PartyReadyCountdown(int remainingSeconds) =>
        $"等待其他玩家准备：{(remainingSeconds < 0 ? 0 : remainingSeconds)}";
}
