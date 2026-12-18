using System.Numerics;
using DeepDungeon.Fsd.Core;
using global::Dalamud.Game.ClientState.Conditions;
using global::Dalamud.Game.ClientState.Objects.Enums;
using global::Dalamud.Game.ClientState.Objects.Types;
using global::Dalamud.Game.ClientState.Statuses;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// 自動停手的對外通道：戰鬥選目標流程每幀問一次，停手期間由這裡決定目標要清掉還是移到自己身上。
/// </summary>
internal static class AutoStopGuard
{
    private static bool _holding;
    private static int _mode;

    internal static bool Holding => _holding;
    internal static string Status { get; private set; } = string.Empty;

    internal static void Apply(bool holding, int mode, string status)
    {
        _holding = holding;
        _mode = mode;
        Status = holding ? status : string.Empty;
    }

    internal static void Clear() => Apply(false, 0, string.Empty);

    /// <summary>回傳 true 表示這一幀的目標選擇由停手接管，呼叫端不再自己挑目標。</summary>
    internal static bool TryHoldCombatChannel()
    {
        if (!_holding) return false;
        if (_mode == (int)AutoStopTargetMode.SelectSelf)
        {
            if (Service.LocalPlayer is { } self && Service.TargetManager.Target?.GameObjectId != self.GameObjectId)
                Service.TargetManager.Target = self;
            return true;
        }
        if (Service.TargetManager.Target is IBattleNpc) Service.TargetManager.Target = null;
        return true;
    }
}

internal partial class FsdEngine
{
    private const float AutoStopScanRange = 40f;

    private readonly AutoStopWatchdog _autoStopWatchdog = new();
    private long _nextAutoStopPoll;
    private string _autoStopSkillSource = "\0";
    private string _autoStopBuffSource = "\0";
    private Dictionary<uint, string> _autoStopSkills = new();
    private Dictionary<uint, string> _autoStopBuffs = new();

    internal unsafe void UpdateAutoStop()
    {
        try
        {
            var farming = _configuration.Farming;
            if (!farming.AutoStopEnabled)
            {
                _autoStopWatchdog.Reset();
                AutoStopGuard.Clear();
                return;
            }

            long now = Environment.TickCount64;
            if (now < _nextAutoStopPoll) return;
            _nextAutoStopPoll = now + 100;

            var player = Service.LocalPlayer;
            if (player is not { IsDead: false, Address: not 0 } ||
                Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] ||
                Service.Condition[ConditionFlag.WatchingCutscene] || Service.Condition[ConditionFlag.WatchingCutscene78])
            {
                _autoStopWatchdog.Reset();
                AutoStopGuard.Clear();
                return;
            }

            var skills = ResolveActionNames(farming.AutoStopSkillNames, ref _autoStopSkillSource, ref _autoStopSkills);
            var buffs = ResolveStatusNames(farming.AutoStopBuffNames, ref _autoStopBuffSource, ref _autoStopBuffs);

            bool castMatched = false;
            string castName = string.Empty;
            if (skills.Count > 0)
                castMatched = TryFindCasting(player, skills, out castName);

            bool buffPresent = false;
            string buffName = string.Empty;
            if (buffs.Count > 0)
                buffPresent = TryFindBuff(player, buffs, out buffName);

            bool holding = _autoStopWatchdog.Update(now, castMatched, castName, buffPresent, buffName,
                farming.AutoStopMaxHoldSeconds);
            AutoStopGuard.Apply(holding, farming.AutoStopTargetMode, _autoStopWatchdog.Reason);
        }
        catch (Exception ex)
        {
            _autoStopWatchdog.Reset();
            AutoStopGuard.Clear();
            try { Service.Log.Warning($"[AutoStop] 判定失敗：{ex.Message}"); } catch { }
        }
    }

    private static bool TryFindCasting(IBattleChara player, Dictionary<uint, string> skills, out string castName)
    {
        castName = string.Empty;
        var origin = player.Position;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc npc || npc.Address == 0 || npc.IsDead || npc.CurrentHp == 0) continue;
            if ((BattleNpcSubKind)npc.SubKind != BattleNpcSubKind.Combatant) continue;
            uint castId = npc.CastActionId;
            if (castId == 0 || !skills.TryGetValue(castId, out var name)) continue;
            if (!npc.IsCasting) continue;
            if (Vector3.DistanceSquared(origin, npc.Position) > AutoStopScanRange * AutoStopScanRange) continue;
            castName = name;
            return true;
        }
        return false;
    }

    private static bool TryFindBuff(IBattleChara player, Dictionary<uint, string> buffs, out string buffName)
    {
        buffName = string.Empty;
        if (TryMatchBuff(player.StatusList, buffs, out buffName)) return true;

        var origin = player.Position;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc npc || npc.Address == 0 || npc.IsDead || npc.CurrentHp == 0) continue;
            if ((BattleNpcSubKind)npc.SubKind != BattleNpcSubKind.Combatant) continue;
            if (Vector3.DistanceSquared(origin, npc.Position) > AutoStopScanRange * AutoStopScanRange) continue;
            if (TryMatchBuff(npc.StatusList, buffs, out buffName)) return true;
        }
        return false;
    }

    private static bool TryMatchBuff(StatusList? statuses, Dictionary<uint, string> buffs, out string buffName)
    {
        buffName = string.Empty;
        if (statuses == null) return false;
        for (int i = 0; i < statuses.Length; i++)
        {
            var status = statuses[i];
            if (status == null) continue;
            if (buffs.TryGetValue(status.StatusId, out var name))
            {
                buffName = name;
                return true;
            }
        }
        return false;
    }

    private static Dictionary<uint, string> ResolveActionNames(string? raw, ref string cacheSource,
        ref Dictionary<uint, string> cache)
    {
        string source = raw ?? string.Empty;
        if (string.Equals(source, cacheSource, StringComparison.Ordinal)) return cache;
        cacheSource = source;
        cache = new Dictionary<uint, string>();
        var wanted = new HashSet<string>(AutoStopNames.Split(raw), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return cache;
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            if (sheet == null) return cache;
            for (int i = 1; i < sheet.Count; i++)
            {
                var name = sheet.GetRowOrDefault((uint)i)?.Name.ToString();
                if (name == null || !wanted.Contains(name)) continue;
                cache[(uint)i] = name;
            }
        }
        catch (Exception ex)
        {
            try { Service.Log.Warning($"[AutoStop] 技能名稱解析失敗：{ex.Message}"); } catch { }
        }
        return cache;
    }

    private static Dictionary<uint, string> ResolveStatusNames(string? raw, ref string cacheSource,
        ref Dictionary<uint, string> cache)
    {
        string source = raw ?? string.Empty;
        if (string.Equals(source, cacheSource, StringComparison.Ordinal)) return cache;
        cacheSource = source;
        cache = new Dictionary<uint, string>();
        var wanted = new HashSet<string>(AutoStopNames.Split(raw), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return cache;
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
            if (sheet == null) return cache;
            for (int i = 1; i < sheet.Count; i++)
            {
                var name = sheet.GetRowOrDefault((uint)i)?.Name.ToString();
                if (name == null || !wanted.Contains(name)) continue;
                cache[(uint)i] = name;
            }
        }
        catch (Exception ex)
        {
            try { Service.Log.Warning($"[AutoStop] Buff 名稱解析失敗：{ex.Message}"); } catch { }
        }
        return cache;
    }
}

