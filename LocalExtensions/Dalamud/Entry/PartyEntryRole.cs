using System;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// 本機在隊伍中的入場角色。
/// 隊伍資料依序取：遊戲的 <c>GroupManager.MainGroup</c>（直讀記憶體）、Dalamud 的 <c>IPartyList</c>、
/// 遊戲跨服隊伍代理 <c>InfoProxyCrossRealm</c> 的成員數。前面幾種都為空時才靠跨服旗標判定。
/// 隊長身分依序用 ContentId、EntityId、跨服旗標比對；全部讀不到才回退為「隊長」（維持原本入場行為）。
/// </summary>
internal static class PartyEntryRole
{
    private static string _lastSignature = string.Empty;
    private static bool _groupReadFailedLogged;
    private static bool _crossRealmProbeFailedLogged;

    internal static int Members => Math.Max(Probe().Members, 1);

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

    /// <summary>UI 用的判定摘要，把每個來源的原始數值都攤開，方便在遊戲內確認判定依據。</summary>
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

    private static bool? Resolve(out string signature)
    {
        PartyState state = Probe();
        ulong selfContentId = SelfContentId;
        uint selfEntityId = Service.LocalPlayer?.EntityId ?? 0;
        bool? resolved;

        if (state.Members <= 1)
        {
            resolved = true;
        }
        else if (selfContentId != 0 && state.LeaderContentId != 0)
        {
            resolved = state.LeaderContentId == selfContentId;
        }
        else if (selfEntityId != 0 && state.LeaderEntityId != 0)
        {
            resolved = state.LeaderEntityId == selfEntityId;
        }
        else
        {
            resolved = state.CrossRealmLeader;
        }

        signature =
            $"src={state.Source} members={state.Members} leaderIndex={state.LeaderIndex} " +
            $"leaderCid={state.LeaderContentId} leaderEid={state.LeaderEntityId} " +
            $"selfCid={selfContentId} selfEid={selfEntityId} " +
            $"cs={(state.ManagerRead ? "ok" : "null")}:{state.CsMembers}/{state.CsLeaderIndex} " +
            $"dl={state.DalamudMembers}/{state.DalamudLeaderIndex} xr={state.CrossRealmMembers} " +
            $"flag={(state.CrossRealmLeader?.ToString() ?? "n/a")} isLeader={(resolved?.ToString() ?? "unknown")}";

        return resolved;
    }

    private static unsafe PartyState Probe()
    {
        bool managerRead = false;
        int csMembers = 0;
        uint csLeaderIndex = 0;
        ulong csLeaderContentId = 0;
        uint csLeaderEntityId = 0;

        try
        {
            var manager = GroupManager.Instance();
            managerRead = manager != null;
            if (manager != null)
            {
                ref var group = ref manager->MainGroup;
                csMembers = group.MemberCount;
                csLeaderIndex = group.PartyLeaderIndex;
                if (csMembers > 0)
                {
                    var slots = group.PartyMembers;
                    if (csLeaderIndex < (uint)slots.Length)
                    {
                        ref var leader = ref slots[(int)csLeaderIndex];
                        csLeaderContentId = leader.ContentId;
                        csLeaderEntityId = leader.EntityId;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (!_groupReadFailedLogged)
            {
                _groupReadFailedLogged = true;
                Service.Log.Warning($"[PartyEntryRole] 直讀 GroupManager 失敗：{ex.Message}");
            }
        }

        int dalamudMembers = 0;
        uint dalamudLeaderIndex = 0;
        ulong dalamudLeaderContentId = 0;
        uint dalamudLeaderEntityId = 0;

        try
        {
            var party = Service.PartyList;
            if (party != null)
            {
                dalamudMembers = party.Length;
                dalamudLeaderIndex = party.PartyLeaderIndex;
                if (dalamudMembers > 0 && dalamudLeaderIndex < (uint)dalamudMembers &&
                    party[(int)dalamudLeaderIndex] is { } leader)
                {
                    dalamudLeaderContentId = (ulong)leader.ContentId;
                    dalamudLeaderEntityId = leader.EntityId;
                }
            }
        }
        catch
        {
            // 服務未注入或尚未就緒時忽略，交由其他來源判定。
        }

        int crossRealmMembers = 0;
        bool? crossRealmLeader = null;
        try
        {
            crossRealmMembers = InfoProxyCrossRealm.GetPartyMemberCount();
            crossRealmLeader = InfoProxyCrossRealm.IsLocalPlayerPartyLeader();
        }
        catch (Exception ex)
        {
            if (!_crossRealmProbeFailedLogged)
            {
                _crossRealmProbeFailedLogged = true;
                Service.Log.Warning($"[PartyEntryRole] 跨服隊伍代理讀取失敗：{ex.Message}");
            }
        }

        int members = Math.Max(csMembers, Math.Max(dalamudMembers, crossRealmMembers));

        return csMembers > 0
            ? new PartyState(members, "cs", csLeaderIndex, csLeaderContentId, csLeaderEntityId,
                managerRead, csMembers, csLeaderIndex, dalamudMembers, dalamudLeaderIndex, crossRealmMembers, crossRealmLeader)
            : dalamudMembers > 0
                ? new PartyState(members, "dalamud", dalamudLeaderIndex, dalamudLeaderContentId, dalamudLeaderEntityId,
                    managerRead, csMembers, csLeaderIndex, dalamudMembers, dalamudLeaderIndex, crossRealmMembers, crossRealmLeader)
                : new PartyState(members, crossRealmMembers > 0 ? "crossrealm" : "none", 0, 0, 0,
                    managerRead, csMembers, csLeaderIndex, dalamudMembers, dalamudLeaderIndex, crossRealmMembers, crossRealmLeader);
    }

    private static ulong SelfContentId => (ulong)(Service.PlayerState?.ContentId ?? 0);

    private readonly record struct PartyState(
        int Members,
        string Source,
        uint LeaderIndex,
        ulong LeaderContentId,
        uint LeaderEntityId,
        bool ManagerRead,
        int CsMembers,
        uint CsLeaderIndex,
        int DalamudMembers,
        uint DalamudLeaderIndex,
        int CrossRealmMembers,
        bool? CrossRealmLeader);
}
