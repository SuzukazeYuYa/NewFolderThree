using System;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// 本機在隊伍中的入場角色。判定順序：
/// 1. 隊長槽位（<see cref="Dalamud.Plugin.Services.IPartyList.PartyLeaderIndex"/>）的 ContentId 與本機比對；
/// 2. ContentId 讀不到時，改比對同一區域內的 EntityId；
/// 3. 仍然讀不到時，問遊戲自己的跨服隊伍旗標；
/// 全部失敗才回退為「隊長」，也就是維持原本的入場行為。每次結果變化都寫一行日誌，
/// 方便在真實組隊環境下確認判定依據。
/// </summary>
internal static class PartyEntryRole
{
    private static string _lastSignature = string.Empty;
    private static bool _crossRealmProbeFailedLogged;

    internal static int Members => Math.Max(Service.PartyList?.Length ?? 1, 1);

    /// <summary>UI 用的判定摘要，直接把原始數值攤開，方便在遊戲內確認隊長判定依據。</summary>
    internal static string DebugSummary
    {
        get
        {
            try
            {
                Resolve(out string signature);
                return signature;
            }
            catch (Exception ex)
            {
                return $"讀取失敗：{ex.Message}";
            }
        }
    }

    internal static bool SelfIsLeader
    {
        get
        {
            bool? resolved;
            string signature;
            try
            {
                resolved = Resolve(out signature);
            }
            catch (Exception ex)
            {
                Service.Log.Warning($"[PartyEntryRole] 判定失敗，按隊長處理：{ex.Message}");
                return true;
            }

            if (!string.Equals(signature, _lastSignature, StringComparison.Ordinal))
            {
                _lastSignature = signature;
                Service.Log.Info($"[PartyEntryRole] {signature}");
            }

            return resolved ?? true;
        }
    }

    private static bool? Resolve(out string signature)
    {
        var party = Service.PartyList;
        int members = party?.Length ?? 1;
        uint leaderIndex = party?.PartyLeaderIndex ?? 0;
        ulong leaderContentId = 0;
        uint leaderEntityId = 0;
        bool? resolved = null;
        bool? gameFlag = CrossRealmLeaderFlag();

        if (members <= 1)
        {
            resolved = true;
        }
        else if (party != null && leaderIndex < (uint)members && party[(int)leaderIndex] is { } leader)
        {
            leaderContentId = (ulong)leader.ContentId;
            leaderEntityId = leader.EntityId;

            ulong selfContentId = SelfContentId;
            if (selfContentId != 0 && leaderContentId != 0)
            {
                resolved = leaderContentId == selfContentId;
            }
            else
            {
                uint selfEntityId = Service.LocalPlayer?.EntityId ?? 0;
                if (selfEntityId != 0 && leaderEntityId != 0) resolved = leaderEntityId == selfEntityId;
            }
        }

        // 成員資料完全讀不到（例如跨服隊伍的 MainGroup 為空）時，改用遊戲自己的旗標。
        if (resolved == null) resolved = gameFlag;
        else if (gameFlag.HasValue && gameFlag.Value != resolved.Value)
        {
            // 兩種來源不一致時仍以成員資料為準，但留下痕跡，方便確認哪一邊才是遊戲真正的判定。
            Service.Log.Warning(
                $"[PartyEntryRole] 判定不一致：成員資料 isLeader={resolved.Value}，遊戲跨服旗標={gameFlag.Value}（採用成員資料）");
        }

        signature =
            $"members={members} leaderIndex={leaderIndex} leaderCid={leaderContentId} leaderEid={leaderEntityId} " +
            $"selfCid={SafeSelfContentId()} selfEid={Service.LocalPlayer?.EntityId ?? 0} " +
            $"gameFlag={gameFlag?.ToString() ?? "n/a"} isLeader={resolved?.ToString() ?? "unknown"}";

        return resolved;
    }

    private static ulong SelfContentId => (ulong)(Service.PlayerState?.ContentId ?? 0);

    private static ulong SafeSelfContentId()
    {
        try
        {
            return SelfContentId;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>遊戲自己的「本機是隊長」旗標（跨服隊伍也適用）。讀不到時回傳 null。</summary>
    private static bool? CrossRealmLeaderFlag()
    {
        try
        {
            return InfoProxyCrossRealm.IsLocalPlayerPartyLeader();
        }
        catch (Exception ex)
        {
            if (!_crossRealmProbeFailedLogged)
            {
                _crossRealmProbeFailedLogged = true;
                Service.Log.Warning($"[PartyEntryRole] 跨服隊長旗標讀取失敗：{ex.Message}");
            }

            return null;
        }
    }
}
