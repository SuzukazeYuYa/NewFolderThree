using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using PreEcho;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private readonly ChestAttempts _bandedAttempts = new();
    // The selected site can change before a dispatched item resolves.
    private (PendingFloorItemUse Request, SiteWorkToken Token, ObjectiveSite Site)? _reliefOrigin;

    private WorkResult WorkChest(in ObjectiveSite site, Vector3 player, FloorObjectEvidenceSnapshot? evidence,
        TravelProgress travel, float dt, DateTime now)
    {
        var floor = _siteSearch!.Floor;
        var ledger = floor.ChestLedger;
        var nav = _navigation!;
        ChestEntry? entry = null;
        if (site.Kind == ObjectiveSiteKind.BandedHoard)
        {
            if (floor.HoardProjection.Fact == HoardFact.Acquired) return WorkResult.Completed;
        }
        else
        {
            if (!ledger.Entries.TryGetValue((uint)site.ActorId, out entry))
                return new(SiteWorkOutcome.Cancelled);
            if (entry.Resolved) return WorkResult.Completed;
            if (entry.OvercapAbandoned || entry.CapacityBlocked ||
                entry.Kind == FloorChestKind.Silver && !FsdChestInteraction.SilverSafe)
                return new(SiteWorkOutcome.PolicySkipped);
        }

        var attempts = entry?.Attempts ?? _bandedAttempts;
        float timeout = site.IncidentalHoard ? 10f : entry == null ? ChestAttempts.Limit : 8f;
        FloorObjectEvidence? seen = null;
        if (evidence is { Available: true })
        {
            if (entry != null && entry.SeenSequence == evidence.RefreshSequence) seen = entry.Object;
            if (entry == null && evidence.BandedChests.Count > 0) seen = evidence.BandedChests[0];
        }
        if (seen is not { IsTargetable: true } target)
        {
            var point = entry?.Position ?? floor.ObservedBandedChest?.Position ?? floor.ExactHoardPosition ?? site.Position;
            var chests = _chests!;
            // 导航落点直接取宝箱坐标（贴身半径），不再停在交互距离的边缘。
            var approach = nav.GoTo(point, chests.StandRadius);
            // 贴身落点走不到（宝箱贴墙，最近可站格超出贴身半径）：退回原来的靠近半径，维持原有找法。
            if (!approach.Arrived && chests.CanWidenStand && travel.StalledSeconds >= 2f)
                chests.WidenStand(entry == null ? 3f : chests.Range.Radius);
            if (travel.Observe(approach, dt, 6, Vector3.Distance(player, point)) is { } reason)
                return WorkResult.Failed(reason);
            if (approach.Arrived && !approach.HazardIntervening && (attempts.MissingSeconds += dt) >= (site.IncidentalHoard ? 10f : ChestAttempts.Limit))
                return WorkResult.Failed(FailureKind.ObservationUnavailable);
            return approach.Arrived ? WorkResult.Wait("chest-observation", attempts.MissingSeconds)
                : WorkResult.Travel(travel);
        }

        attempts.MissingSeconds = 0;
        if (attempts.ReplySeconds >= timeout)
            return WorkResult.Failed(FailureKind.InteractionUnconfirmed);
        var receipt = _chests!.Approach(nav, target, attempts);
        if (travel.Observe(receipt, dt, 6, Vector3.Distance(player, target.Position)) is { } failed)
            return attempts.AlternateFrom.HasValue && failed == FailureKind.Unreachable
                ? WorkResult.Failed(FailureKind.InteractionUnconfirmed)
                : WorkResult.Failed(failed, receipt.Exhaustion);

        bool pending = _chests.Awaiting(attempts);
        if (!receipt.Arrived || receipt.HazardIntervening || MechanicExecutionState.ActionsBlocked)
            return pending ? WorkResult.Wait("chest-reply", attempts.ReplySeconds, true) : WorkResult.Travel(travel);

        if (entry != null)
        {
            var before = ItemUse.Pending;
            var relief = ResolveCoordChestOvercap(entry);
            if (before == null && ItemUse.Pending is { } request)
                _reliefOrigin = (request, _executing, site);
            if (relief == ChestOvercapProgress.PolicySkipped) return new(SiteWorkOutcome.PolicySkipped);
            if (relief == ChestOvercapProgress.Waiting)
            {
                // A dispatched item has its own confirmation and retry policy.
                if (ItemUse.Pending != null) return WorkResult.Wait("inventory-change", protect: true);
                entry.InventoryWait += dt;
                if (DungeonId == 3 && entry.Kind == FloorChestKind.Silver && entry.InventoryWait >= 8f)
                    return WorkResult.Failed(FailureKind.InventoryUnconfirmed);
                if (entry.InventoryWait >= ChestAttempts.Limit)
                {
                    if (entry.Kind == FloorChestKind.Gold && entry.PendingGoldOvercapSlotIndex.HasValue)
                    {
                        entry.AbandonOvercap();
                        return new(SiteWorkOutcome.PolicySkipped);
                    }
                    return WorkResult.Failed(FailureKind.InventoryUnconfirmed);
                }
                return WorkResult.Wait("inventory-dispatch", entry.InventoryWait, true);
            }
            if (ledger.LastDispatch is { } last && last.Kind == entry.Kind && last.EntityId != entry.EntityId &&
                now - last.DispatchedAtUtc <= FloorChestLedger.ReplyWindow) return WorkResult.Wait("prior-chest-reply");
            if (entry.Kind == FloorChestKind.Gold && entry.PendingGoldOvercapSlotIndex == null &&
                !entry.OvercapAbandoned && _chatWatchers?.LastChestOvercap is { } overcapAt &&
                now >= overcapAt && (now - overcapAt).TotalMilliseconds < 1500)
                return WorkResult.Wait("chest-overcap");
        }

        // Log 579 / in-combat rejection is a state precondition, not a bad
        // movement path. Wait for the state to clear instead of hammering the
        // native interaction or charging the reply timeout.
        if (_normalActivity.InCombat)
            return WorkResult.Wait("chest-combat", protect: true);
        if (_chests.StateBlocked(attempts, now))
            return WorkResult.Wait("chest-state", attempts.StateBlocks, true);
        if (!_chests.RetryDue(attempts, now))
            return WorkResult.Wait(pending ? "chest-reply" : "chest-retry", attempts.ReplySeconds, pending);
        if (_chests.TryDispatch(target, entry?.Kind, now, attempts, evidence!.RefreshSequence, ledger, site.IncidentalHoard) || pending)
            return WorkResult.Wait(attempts.LastBlock ?? "chest-reply", attempts.ReplySeconds, true);
        attempts.BlockedSeconds += dt;
        return attempts.BlockedSeconds >= ChestAttempts.Limit
            ? WorkResult.Failed(FailureKind.Blocked)
            : WorkResult.Wait(attempts.LastBlock ?? "chest-dispatch", attempts.BlockedSeconds);
    }
}
