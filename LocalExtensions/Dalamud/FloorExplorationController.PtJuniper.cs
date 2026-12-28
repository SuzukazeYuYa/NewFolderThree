using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    /// <summary>Use 杜松香·宿命 (Poisonfruit, stone 1) on ordinary floors
    /// when the stock covers every remaining floor up to the target.</summary>
    internal unsafe bool TryUsePtPoisonfruitNoWaste(InstanceContentDeepDungeon* dd)
    {
        var plan = _ctx.FarmingPlan;
        if (dd == null || DungeonId != 4 || dd->DeepDungeonId != 4 || Kind != FloorRuntimeKind.Normal ||
            _phase is not (FloorPhase.FloorSetup or FloorPhase.FloorActive) ||
            plan is not { DungeonId: 4 } || !_ctx.Configuration.Farming.PtPoisonfruitNoWaste ||
            _ctx.StatusIsError || !_ctx.EntryReadyForDuty || _ctx.DutyCompletionObserved ||
            _ctx.DutyFailureObserved || _ctx.AttemptAborted ||
            _ctx.CancellationSource.IsCancellationRequested || _ctx.Duty.StateReadFailed ||
            _ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning ||
            Service.LocalPlayer is not { IsDead: false } || ItemUse.DispatchedThisUpdate)
            return false;
        if (!DeepDungeonFloorItemUsePolicy.CanUseStones(4, dd->DeepDungeonBanId)) return false;

        if (ItemUse.Pending is { } pending)
            return pending.Key is { Kind: FloorItemUseKind.Stone, ItemId: PtJuniperPolicy.PoisonfruitStoneId };

        if (Survey.NaturalPoisonfruitAttempted ||
            _ctx.Knowledge.Floor?.WasStoneUseConfirmed(PtJuniperPolicy.PoisonfruitStoneId) == true)
            return false;

        int available = GetStoneCountAvailableForFloorUse(PtJuniperPolicy.PoisonfruitStoneId);
        if (!PtJuniperPolicy.ShouldUse(plan, dd->Floor, available)) return false;
        if (!CanAttemptPomanderUse()) return false;

        int target = PtJuniperPolicy.GetTargetFloor(plan);
        int remaining = target - dd->Floor;
        string reason = $"PT Poisonfruit no-waste ({available}/{remaining})";
        if (!TryDispatchFloorStone(PtJuniperPolicy.PoisonfruitStoneId, dd, reason,
                FloorItemUsePurpose.NaturalPoisonfruit)) return false;
        _magiciteAwaitingRelease = true;
        RecordReplayEvent?.Invoke("pt-poisonfruit-no-waste-used", new
        {
            floor = dd->Floor, target, available, remaining, reason
        });
        return true;
    }

    /// <summary>Directly use 杜松香·敏慧 (Mazeroot, stone 2) on an ordinary
    /// floor whenever one is available and the option is enabled.</summary>
    internal unsafe bool TryUsePtMazerootDirect(InstanceContentDeepDungeon* dd)
    {
        if (dd == null || DungeonId != 4 || dd->DeepDungeonId != 4 || Kind != FloorRuntimeKind.Normal ||
            _phase is not (FloorPhase.FloorSetup or FloorPhase.FloorActive) ||
            !_ctx.Configuration.Farming.PtMazerootDirectUse ||
            _ctx.StatusIsError || !_ctx.EntryReadyForDuty || _ctx.DutyCompletionObserved ||
            _ctx.DutyFailureObserved || _ctx.AttemptAborted ||
            _ctx.CancellationSource.IsCancellationRequested || _ctx.Duty.StateReadFailed ||
            _ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning ||
            Service.LocalPlayer is not { IsDead: false } || ItemUse.DispatchedThisUpdate)
            return false;
        if (!DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId)) return false;

        if (ItemUse.Pending is { } pending)
            return pending.Key is { Kind: FloorItemUseKind.Stone, ItemId: 2 };

        if (Survey.NaturalMazerootAttemptedOrAdopted ||
            _ctx.Knowledge.Floor?.WasStoneUseConfirmed(2) == true)
            return false;

        int available = GetStoneCountAvailableForFloorUse(2);
        if (available <= 0) return false;
        if (!CanAttemptPomanderUse()) return false;

        const string reason = "PT Mazeroot direct use";
        if (!TryDispatchFloorStone(2, dd, reason, FloorItemUsePurpose.NaturalPassageMazeroot)) return false;
        RecordReplayEvent?.Invoke("pt-mazeroot-direct-used", new { floor = dd->Floor, available, reason });
        return true;
    }
}
