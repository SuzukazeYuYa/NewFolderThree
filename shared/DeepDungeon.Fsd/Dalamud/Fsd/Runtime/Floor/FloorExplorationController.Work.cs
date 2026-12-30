using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Search;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using PreEcho;
using WaitFor = DeepDungeon.Fsd.Dalamud.Coord.ObjectiveSiteDriver.WaitFor;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private SiteWorkToken _executing;

    // Logging only. Navigation and work decisions never read these samples.
    private readonly record struct TraceDecision(SiteWorkToken Token, ObjectiveSiteKind? Kind,
        NavigationStatus Navigation, string? Failure, bool Hazard, bool Safety, bool Combat,
        int StableRoom, string? Wait, SiteWorkOutcome? Outcome);
    private TraceDecision? _logged;
    private (int X, int Z, int Room) _lastPosition;
    private long _lastSummaryMs;
    private int _repeatTicks;

    private long _lastWorkMs;
    private Vector3? _idleAnchor;
    // Only the observation history survives. Switching wait reasons cannot
    // spend time accumulated under another precondition.
    private (WaitFor Reason, float Seconds, float BestHealth) _wait;
    private long _waitSinceMs;
    private string? _blockedReason;
    private long _blockedSinceMs;
    private long _lastStallNoticeMs;
    private string _lastStallCategory = "";
    private long _stuckProgressAtMs;
    private Vector3 _stuckAnchor;
    private string _stuckKey = "";

    private enum DecisionKind { Execute, Waiting, Blocked, Completed }

    private (string Category, string Detail) ClassifyStall(string? wait, ObjectiveSiteKind? kind, string status)
    {
        string w = wait ?? "";
        string lower = w.ToLowerInvariant();
        if (lower.Contains("navigation") || _navigation?.Receipt.Status is NavigationStatus.Failed
            or NavigationStatus.NoPath or NavigationStatus.Unreachable or NavigationStatus.Unavailable)
            return ("导航", $"目标 {(kind?.ToString() ?? "无")}，移动未到达：{status}");
        bool chestMentioned = status.Contains("chest", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("宝箱") || status.Contains("库存") || status.Contains("开箱");
        if (lower.Contains("chest") || lower.Contains("inventory") || chestMentioned ||
            kind is ObjectiveSiteKind.ConfirmedChest or ObjectiveSiteKind.BandedHoard)
            return ("开箱", $"宝箱处理未完成：{status}");
        if (lower is "attack-position" or "attack-or-target-change" or "ground-pull" or "sustaining-damage"
            or "aggro-or-combat-end" || status.Contains("输出") || status.Contains("攻击") || status.Contains("仇恨"))
            return ("打怪", $"战斗/攻击目标处理未完成：{status}");
        if (kind is ObjectiveSiteKind.Passage or ObjectiveSiteKind.PassageSearch ||
            lower.Contains("passage") || status.Contains("出口") || status.Contains("传送"))
            return ("换层/出口", $"前往出口未完成：{status}");
        if (lower.Contains("hoard") || lower.Contains("intuition") || lower.Contains("scan") ||
            lower.Contains("probe") || kind is ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator or ObjectiveSiteKind.Candidate)
            return ("探索/寻宝", $"探索目标未完成：{status}");
        return ("导航/移动", status);
    }

    private void ReportStallAndRecover(Vector3 player, string? wait, ObjectiveSiteKind? kind, string status,
        float seconds, bool recover = true)
    {
        long now = Environment.TickCount64;
        var (category, detail) = ClassifyStall(wait, kind, status);
        string action = wait switch
        {
            "Inventory" => "正在重新检查宝箱库存/道具条件后重试。",
            "SilverHealth" => "正在检查并跳过不安全的银箱后继续。",
            _ => category switch
            {
                "开箱" => "正在重置开箱交互状态并重新尝试开箱。",
                "换层/出口" => "正在重置出口接近与传送状态后重试。",
                "打怪" => "正在重置战斗目标与站位后重试。",
                "探索/寻宝" => "正在重新扫描并重试探查。",
                _ => "正在重置导航与工作状态后重试。"
            }
        };
        if (recover && (now - _lastStallNoticeMs >= 12000 || category != _lastStallCategory))
        {
            _lastStallNoticeMs = now;
            _lastStallCategory = category;
            Service.Chat.Print($"[NF3] 第 {Floor} 层卡住了（{category}）：{detail}（约 {seconds:0} 秒无进展）。{action}");
        }
        RecordReplayEvent?.Invoke("floor-work-stalled", new
        {
            floor = Floor, category, detail, action, wait, status, seconds,
            floorGeneration = Generation, recover
        });
        if (!recover) return;

        if (wait == "SilverHealth") TrySkipUnsafeSilverChests("low-health-stall");
        _navigation?.Cancel();
        _groundPull.Interrupt();
        _coordRecoveryController?.Suspend();
        ResetInteractionRetryState();
        Objectives.ClearObjectiveDecision();
        _executing = default;
        _idleAnchor = null;
        _wait = default;
        _waitSinceMs = 0;
        _blockedReason = null;
        _blockedSinceMs = 0;
        _lastWorkMs = 0;
        _stuckKey = "";
        _stuckAnchor = player;
        _stuckProgressAtMs = now;
    }

    private void ResetInteractionRetryState()
    {
        _chests?.ResetStalledWork();
        var ledger = _ctx?.Knowledge?.Floor?.ChestLedger;
        if (ledger != null)
            foreach (var entry in ledger.Entries.Values)
                entry.ResetInteractionRetries();
        _quota.Reset();
        _probe.Reset();
        _passage.Reset();
        _siteDriver?.ResetStalledWork();
    }

    // Out-of-combat HP does not necessarily recover on its own; waiting for a
    // silver chest forever would stop the floor. Skip only unsafe silver
    // chests after the health wait has already timed out.
    private void TrySkipUnsafeSilverChests(string reason)
    {
        var ledger = _ctx?.Knowledge?.Floor?.ChestLedger;
        if (ledger == null || FsdChestInteraction.SilverSafe) return;
        bool skipped = false;
        foreach (var entry in ledger.Entries.Values)
        {
            if (entry.OvercapAbandoned || entry.Resolved ||
                entry.Kind != FloorChestKind.Silver || FsdChestInteraction.SilverSafe) continue;
            entry.AbandonOvercap();
            skipped = true;
        }
        if (skipped)
            RecordReplayEvent?.Invoke("silver-chest-low-health-skipped", new { floor = Floor, reason });
    }

    private void ObserveStuck(Vector3 player, ObjectiveSite? head, in WorkResult result, NavigationSurface nav)
    {
        long now = Environment.TickCount64;
        if (_stuckProgressAtMs == 0) _stuckProgressAtMs = now;
        if (nav.NeedsSafetyPlan)
        {
            _stuckProgressAtMs = now;
            _stuckAnchor = player;
            _stuckKey = "";
            return;
        }
        // Teammates may still be finishing required work while this client
        // waits on the live passage; re-navigating cannot help that wait.
        bool partyPassageWait = result.WaitingFor == "floor-change" &&
            (PartyScenario.Current != null || (Service.PartyList?.Length ?? 1) > 1);
        bool combatWait = (result.WaitingFor is "chest-combat" or "passage-clear" or "aggro-or-combat-end") && _normalActivity.InCombat;
        bool productive = result.WaitingFor == "sustaining-damage" || partyPassageWait || combatWait;
        string key = $"{head?.Kind}:{head?.Key}|{result.WaitingFor}|{nav.Receipt.Status}";
        bool moved = Vector3.DistanceSquared(player, _stuckAnchor) > 1f;
        if (moved || key != _stuckKey || result.Outcome != null || productive)
        {
            _stuckAnchor = player;
            _stuckProgressAtMs = now;
            _stuckKey = key;
            return;
        }
        if (now - _stuckProgressAtMs < 20000) return;
        ReportStallAndRecover(player, result.WaitingFor, head?.Kind, _status, (now - _stuckProgressAtMs) / 1000f);
    }

    // Derived each frame. Harvest completion can supersede an otherwise
    // necessary passage, but a deferred or failed required chest cannot.
    internal unsafe bool FinishFloorDecision(InstanceContentDeepDungeon* dd)
    {
        if (!UsesSiteCoordination || _phase != FloorPhase.FloorActive || _siteDriver is not { } driver ||
            Service.LocalPlayer is not { IsDead: false } player) return false;
        if (_ctx.AttemptAborted) return true;
        var decision = ShouldFinishHarvest(dd) ? DecisionKind.Completed
            : driver.Head.HasValue || _normalActivity.InCombat ? DecisionKind.Execute
            : driver.Work is { RequiredFailure: not null } ? DecisionKind.Blocked
            : DecisionKind.Waiting;
        if (decision == DecisionKind.Completed)
        {
            FinishHarvest();
            return true;
        }
        if (decision == DecisionKind.Execute)
        {
            _wait = default;
            _waitSinceMs = 0;
            _blockedReason = null;
            _blockedSinceMs = 0;
            return false;
        }
        long nowMs = Environment.TickCount64;
        if (decision == DecisionKind.Blocked)
        {
            string reasonText = driver.Work!.Value.RequiredFailure!;
            if (_blockedReason != reasonText) { _blockedReason = reasonText; _blockedSinceMs = nowMs; }
            if (nowMs - _blockedSinceMs < 10000) return false;
            ReportStallAndRecover(player.Position, "blocked", null, reasonText, (nowMs - _blockedSinceMs) / 1000f);
            return false;
        }
        var wait = driver.Work?.Waiting ?? WaitFor.Map;
        float health = wait == WaitFor.SilverHealth ? player.CurrentHp / (float)Math.Max(1u, player.MaxHp) : 0;
        if (_wait.Reason != wait || health > _wait.BestHealth || _waitSinceMs == 0)
        {
            _wait = (wait, 0, health);
            _waitSinceMs = nowMs;
        }
        float elapsed = (nowMs - _waitSinceMs) / 1000f;
        _wait = (wait, elapsed, Math.Max(_wait.BestHealth, health));
        if (elapsed < 15f) return false;
        ReportStallAndRecover(player.Position, wait.ToString(), null, driver.Status, elapsed);
        return false;
    }

    private readonly ProbeContact _probe = new();
    private readonly PassageContact _passage = new();
    private readonly QuotaSearch _quota = new();

    private FloorObjectiveKind CurrentObjective => _siteDriver?.Head?.Kind switch
    {
        null => FloorObjectiveKind.None,
        ObjectiveSiteKind.ConfirmedChest => FloorObjectiveKind.OpenPlannedChest,
        ObjectiveSiteKind.BandedHoard => FloorObjectiveKind.OpenVisibleBandedChest,
        ObjectiveSiteKind.Passage => FloorObjectiveKind.EnterPassage,
        ObjectiveSiteKind.Quota => FloorObjectiveKind.FinishCombatBeforePassage,
        ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator => FloorObjectiveKind.CompleteKnownHoard,
        ObjectiveSiteKind.PassageSearch => FloorObjectiveKind.FindPassage,
        _ => FloorObjectiveKind.DiscoverHoard
    };

    private void BreakContact()
    {
        _probe.Reset();
        _passage.Reset();
        _quota.BreakContact();
        _idleAnchor = null;
        _lastWorkMs = 0;
        _executing = default;
        if (_siteDriver != null) _siteDriver.CommitProtected = false;
    }

    private void MaintainSafety(Vector3 player)
    {
        if (_navigation!.NeedsSafetyPlan)
            _navigation.Hold(_idleAnchor ??= player);
        else
        {
            _idleAnchor = null;
            if (_navigation.Receipt.Status != NavigationStatus.Idle) _navigation.Cancel();
        }
    }

    private bool PrioritizeThreat(in FloorCombatPlan plan) =>
        plan.Urgent && _ctx.FarmingPlan?.ReusesSave != true &&
        !(plan.PassageOpen && _ctx.Configuration.Farming.PassageMoveInCombat &&
          _siteDriver?.Head is { Kind: ObjectiveSiteKind.Passage or ObjectiveSiteKind.PassageSearch });

    private bool UpdateEscape(NavigationSurface nav, Vector3 player, DateTime now)
    {
        if (nav.NeedsSafetyPlan || nav.Escape is not { } field || field.Retreat(player, now, Retreating) is not { } exit)
            return false;
        nav.Escape = null;
        _idleAnchor = null;

        // Keep the site and its budget. A real cast still owns the timed route.
        _groundPull.Interrupt();
        _coordRecoveryController?.Suspend();
        nav.GoTo(exit, NavigationRange.MovementTolerance);
        _status = $"预留退路 · 撤离余裕 {field.Slack(player, now):0.0}s";
        return true;
    }

    private unsafe ulong? ExecuteFloorWork(InstanceContentDeepDungeon* dd, Vector3 player, bool dead, in FloorCombatPlan combat)
    {
        var search = _siteSearch!;
        // Interrupt execution, never retire the route's chest/probe as combat work.
        bool defend = PrioritizeThreat(combat);
        var head = defend ? null : search.Head;
        var token = defend ? default : search.HeadToken;
        var objective = defend ? FloorObjectiveKind.FinishCombatBeforePassage : CurrentObjective;
        var nav = _navigation!;
        var now = DateTime.UtcNow;
        var ms = Environment.TickCount64;
        bool continuing = _executing == token && !Retreating;
        if (_executing != token || dead)
        {
            nav.Cancel();
            BreakContact();
            _executing = token;
        }
        var dt = _lastWorkMs == 0 ? 0 : Math.Clamp((ms - _lastWorkMs) / 1000f, 0, .5f);
        _lastWorkMs = ms;
        if (dead) return null;
        Retreating = UpdateEscape(nav, player, now);
        if (Retreating && continuing) _siteDriver!.ObserveUnsafeApproach(token, player);
        if (Retreating) return null;
        if (HoardHazardPriorityPolicy.ShouldPreemptObjective(nav.NeedsSafetyPlan, dead, objective))
        {
            _probe.Reset();
            MaintainSafety(player);
            _status = "优先避开危险区域";
            return null;
        }
        WorkResult result;
        if (defend)
        {
            result = WorkQuota(player, dt, combat);
            _status = $"优先处理高危仇恨 · {_status}";
        }
        else if (head is not { } site)
        {
            MaintainSafety(player);
            if (_wait.Reason != WaitFor.None && !_normalActivity.InCombat && !nav.NeedsSafetyPlan &&
                !Gameplay.Dalamud.Movement.UserMovementInput.IsActive &&
                (_wait.Reason is not (WaitFor.Inventory or WaitFor.Intuition) || ItemUse.Pending == null))
                _wait.Seconds += dt;
            result = WorkResult.Wait(_siteDriver!.Status, _wait.Seconds);
        }
        else
        {
            if (site.Kind != ObjectiveSiteKind.Quota)
                _idleAnchor = null;
            var travel = _siteDriver!.HeadTravel;
            var evidence = ObjectEvidence.Current;
            result = site.Kind switch
            {
                ObjectiveSiteKind.ConfirmedChest or ObjectiveSiteKind.BandedHoard =>
                    WorkChest(site, player, evidence, travel, dt, now),
                ObjectiveSiteKind.Passage => _passage.Update(nav, travel, site, player, evidence,
                    _normalActivity.InCombat, dt, MapPos.TryGetRoomCenter(dd, site.RoomIndex, out var center) ? center : null,
                    site.ActorId != 0 ? ResolvePassageWalkingPosition(site.Position) : site.Position),
                ObjectiveSiteKind.Quota => WorkQuota(player, dt, combat),
                _ => _probe.Update(nav, travel, site, player, evidence, dt, Floor, LastObservedRoomIndex,
                    search.Floor.HoardProjection.Fact is HoardFact.Revealed or HoardFact.Acquired)
            };
            search.CommitProtected = result.Protect;
            if (result.WaitingFor is { } waiting && site.Kind != ObjectiveSiteKind.Quota)
                _status = $"{site.Kind} · {waiting} · {result.Seconds:0.0}s";
            if (result.Outcome is { } outcome)
            {
                search.ReportWorkOutcome(token, site, outcome, result.Failure, result.Exhaustion);
                RecordReplayEvent?.Invoke("coord-op-retired", new
                {
                    op = site.Kind.ToString(), objective = objective.ToString(), status = outcome.ToString(),
                    failure = result.Failure?.ToString(), attempts = travel.Failures, key = token.Key,
                    attempt = token.Attempt, reason = nav.Receipt.FailureReason
                });
                BreakContact();
                MaintainSafety(player);
            }
        }

        ObserveStuck(player, head, result, nav);
        if (nav.Escape is { } field && float.IsNegativeInfinity(field.Slack(player, now)))
            _status = "目前没有通往圈外的退路，等待范围变化或实际读条";
        else if (nav.UnsafeStep is { } step)
        {
            _siteDriver!.ObserveUnsafeApproach(token, step);
            _status = "等待安全通行空窗";
        }
        var rawRoom = RoomGraph.GetLocalPlayerRoomIndex(dd);
        var sample = ((int)Math.Round(player.X * 10d, MidpointRounding.AwayFromZero),
            (int)Math.Round(player.Z * 10d, MidpointRounding.AwayFromZero), rawRoom);
        bool moved = _lastPosition != sample;
        _lastPosition = sample;
        var receipt = nav.Receipt;
        var decision = new TraceDecision(token, head?.Kind, receipt.Status, receipt.FailureReason,
            receipt.HazardIntervening, nav.NeedsSafetyPlan, _normalActivity.InCombat, _siteDriver!.StableRoom,
            result.WaitingFor, result.Outcome);
        if (decision == _logged && ms - _lastSummaryMs < 5000)
        {
            ++_repeatTicks;
            if (moved)
                RecordReplayEvent?.Invoke("coord-pos", new { pos = FormattableString.Invariant($"{player.X:0.0},{player.Z:0.0}"), room = rawRoom });
            return result.ClearingTarget;
        }

        RecordReplayEvent?.Invoke("coord-tick", new
        {
            floor = Floor, objective = objective.ToString(), op = defend ? "Defend" : head?.Kind.ToString(),
            pos = FormattableString.Invariant($"{player.X:0.0},{player.Z:0.0}"),
            head = head is { } h ? $"{h.Kind}:{h.Key} @{h.Position.X:0.0},{h.Position.Z:0.0} d={Vector3.Distance(player, h.Position):0.0}" : null,
            wait = result.WaitingFor, seconds = result.Seconds, outcome = result.Outcome?.ToString(),
            navFailure = receipt.FailureReason, navigation = receipt.Status.ToString(),
            receipt.PendingPlanId, receipt.FailedPlanId, receipt.SearchExpanded, receipt.FixedNoPath,
            receipt.HazardIntervening, mechanicEngaged = decision.Safety,
            room = decision.StableRoom, rawRoom, inCombat = decision.Combat,
            previousTicks = _repeatTicks, previousMs = _logged.HasValue ? ms - _lastSummaryMs : 0
        });
        _logged = decision;
        _lastSummaryMs = ms;
        _repeatTicks = 0;
        return result.ClearingTarget;
    }

    private WorkResult WorkQuota(Vector3 player, float dt, in FloorCombatPlan combat)
    {
        if (combat.PassageOpen && !combat.InCombat) return WorkResult.Completed;
        if (_navigation!.NeedsSafetyPlan)
        {
            _quota.Reset();
            _groundPull.Interrupt();
            if (combat.Productive && combat.Attack is { } activeEnemy)
                _coordRecoveryController?.ObserveOutput(_navigation, activeEnemy.GameObjectId);
            MaintainSafety(player);
            _status = "优先避开危险区域";
            return WorkResult.Wait("hazard-avoidance");
        }
        if (combat.Productive && combat.Attack is { } enemy)
        {
            _quota.Reset();
            _groundPull.Interrupt();
            _coordRecoveryController?.ObserveOutput(_navigation!, enemy.GameObjectId);
            MaintainSafety(player);
            _status = "持续输出，等待下一次伤害或战况改变";
            return WorkResult.Wait("sustaining-damage");
        }
        if (SelectClearingTarget(player, combat) is { } target)
        {
            _quota.Reset();
            _idleAnchor = null;
            _status = "取得攻击站位";
            var id = NavigateToAttack(target);
            return WorkResult.Wait(_groundPull.TargetId != 0 ? "ground-pull" :
                _coordRecoveryController?.WaitingFor ?? "attack-or-target-change", _coordRecoveryController?.StalledSeconds ?? 0)
                with { ClearingTarget = id };
        }
        if (_normalActivity.InCombat || _normalActivity.PassageOpen)
        {
            _quota.BreakContact();
            _navigation!.Hold(_idleAnchor ??= player);
            return WorkResult.Wait("aggro-or-combat-end");
        }
        _idleAnchor = null;
        return _quota.Update(_siteSearch!, _navigation!, player, dt);
    }
}

internal readonly record struct WorkResult(SiteWorkOutcome? Outcome, FailureKind? Failure = null,
    NavigationRegionExhaustion? Exhaustion = null, bool Protect = false,
    string? WaitingFor = null, float Seconds = 0, ulong? ClearingTarget = null)
{
    internal static WorkResult Completed => new(SiteWorkOutcome.Completed);
    internal static WorkResult Wait(string reason, float seconds = 0, bool protect = false) =>
        new(null, Protect: protect, WaitingFor: reason, Seconds: seconds);
    internal static WorkResult Travel(TravelProgress progress) => Wait("navigation", progress.StalledSeconds);
    internal static WorkResult Failed(FailureKind reason, NavigationRegionExhaustion? proof = null) =>
        new(SiteWorkOutcome.Failed, reason, proof);
}
