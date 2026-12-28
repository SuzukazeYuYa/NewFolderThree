using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Gameplay.Dalamud.Movement;
using Gameplay.Dalamud.World;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

/// <summary>One entry/exit attempt. Session owns continuation, prepared source and climb progress.</summary>
internal sealed partial class FarmingScenario(FarmingSession session,
    CurrentDutyContinuation? currentDutyContinuation = null) : IScenario
{
    private readonly CurrentDutyContinuation? _currentDutyContinuation = currentDutyContinuation;
    private readonly SummitRetryTiming _summitRetryTiming = new();
    private readonly DungeonData _dungeon = DungeonCatalog.TryGetByDungeonId(session.Plan.DungeonId, out var d)
        ? d
        : DungeonCatalog.PilgrimsTraverse;
    private RunContext? _context;
    private DungeonEntryController? _entry;
    private DungeonEntranceTravel? _entranceTravel;
    private DungeonEntryController? _verification;
    private DungeonExitController? _exit;
    private GenericDeleteSaveFlow? _delete;
    private GenericDeleteSaveFlow? _freeSaveSlot;
    private GenericDeleteSaveFlow? _forceDelete;
    private GenericDeleteSaveFlow? _postExitDelete;
    private bool _forceDeleteDone, _postExitDeleteDone;
    private long _freeSaveSlotStartedAt;
    private bool _creatingSave, _entered, _restDone, _complete, _recoverFailure, _aborted;
    private bool _retryMovementReady;
    private long _leaderPartyHoldStartedAt;
    private bool _startPartyHoldDone;
    private int _entryFloor;
    private FarmingSessionDecision? _exitDecision;
    internal bool CanRequestPause => _entered && !_complete && session.SourceSlot.HasValue &&
        session.Plan is { IsProgression: true, HoldAfterClear: false, StopAfterFloor: null } &&
        _context is { Duty.IsInDuty: true, DutyFailureObserved: false, AttemptAborted: false };

    internal void CancelPause()
    {
        if (_complete || session.PersistPause == null) return;
        session.PersistPause = null;
        if (_verification == null) return;
        _verification.Dispose();
        _verification = null;
        if (_context is { } ctx)
            ctx.StatusLine = "已取消暂停，将继续原流程。";
    }

    public string Name => $"{DungeonShortLabel(session.Plan.DungeonId)} {session.Plan.DisplayName} ({(session.Plan.SaveUse == SaveUse.Prepared ? session.Source.Description : $"{session.NextFloor} 層")})";
    public bool IsComplete => _complete;
    public bool ShouldLoop => (_recoverFailure || !_aborted) && !_stopAfterAttempt;
    public bool CountsAsCycle { get; private set; }
    public bool RecoversDutyFailure => _recoverFailure;
    public bool RequiresDutyCompletionEvent => !_secondAlreadyComplete && !session.Plan.ReusesSave && !_recoverFailure && !_aborted;

    internal void SuspendForReconnect()
    {
        ResetSummitRetryTiming();
        _entranceTravel?.Dispose();
        _entranceTravel = null;
    }

    internal void ResetSummitRetryTiming() => _summitRetryTiming.Reset();

    // Re-entry keeps the session and verifies the previous save before acting.
    internal bool NeedsReentryAfterReconnect(out string? error)
    {
        error = null;
        if (_context is not { } ctx)
            return false;
        if (ctx.Duty.IsInDuty)
        {
            bool resultRoom = ctx.TerminalRewardsRequired && ctx.Duty.Floor == _entryFloor + 10 &&
                ctx.Duty.CurrentFloorKind == DeepDungeonFloorKind.Result;
            bool sameGroup = !_entered || ctx.Duty.Floor >= _entryFloor && ctx.Duty.Floor < _entryFloor + 10;
            if (ctx.Duty.DungeonId != _dungeon.DutyDungeonId || !sameGroup && !resultRoom)
                error = "重连后所在的副本或层组与中断时不符，FSD 已停止。";
            return false;
        }
        if (!_entered)
        {
            // Keep any bound slot, refreshing the surrounding UI observations.
            _entry?.Prepare(ctx);
            if (_freeSaveSlot != null)
                _freeSaveSlotStartedAt = Environment.TickCount64;
            return false;
        }
        if (ctx.DutyCompletionObserved || ctx.DutyFailureObserved || ctx.AttemptAborted ||
            session.Plan.ReusesSave && ctx.HarvestComplete)
            return false;
        if (session.OwnedSlot >= 0 || session.Source.Pinned != null)
            return true;
        error = "原副本已结束，无法确认可重新进入的存档，FSD 已停止。";
        return false;
    }

    public void Initialize(RunContext context)
    {
        _context = context;
        context.ResetAttemptState();
        context.FarmingPlan = session.Plan;
        var plan = session.Plan;
        context.RunOptions.Set(new RunOptions
        {
            OpenGold = session.OpenGold,
            OpenSilver = session.OpenSilver,
            OpenBronze = session.OpenBronze,
            BandedEnabled = session.BandedEnabled,
            HarvestChestsRequired = plan.Mode == FarmingMode.Aetherpool,
            DiscoveryOnly = plan.Mode == FarmingMode.HoardDiscovery,
            LeaveMode = LeaveMode.AfterFinishDungeon,
            RequireValidatedAbandonPrompt = true
        });
        if (_currentDutyContinuation is { } continuation)
        {
            if (continuation.DungeonId == 3) context.AttachedOrthosFloor = continuation.CurrentFloor;
            // The player is already inside the duty. Attach to the observed
            // ten-floor block and never open the entry UI or re-enter it.
            _entryFloor = continuation.BlockStartFloor;
            _entered = true;
            context.EntryReadyForDuty = true;
            context.TerminalRewardsRequired = _entryFloor + 9 == session.Plan.MaxFloor;
            context.PreparedSaveDescription = $"现场接续，{continuation.CurrentFloor} 层（{continuation.BlockStartFloor}-{continuation.BlockEndFloor}）";
            context.StatusLine = continuation.IsResultFloor
                ? $"现场接续：第 {continuation.CurrentFloor} 层（终局奖励流程）。"
                : continuation.IsTenFloorBoundary
                ? $"现场接续：第 {continuation.CurrentFloor} 层（十层首领区块）。"
                : $"现场接续：第 {continuation.CurrentFloor} 层（{continuation.BlockStartFloor}-{continuation.BlockEndFloor} 层区块）。";
            Service.Log.Info($"[Farming] Attached to current duty: dungeon={continuation.DungeonId}, floor={continuation.CurrentFloor}, block={continuation.BlockStartFloor}-{continuation.BlockEndFloor}, boundary={continuation.IsTenFloorBoundary}");
        }
        else
        {
            // Entry/attachment is selected from fresh observations in Update.
            // Until then no floor controller may act on this attempt.
            context.EntryReadyForDuty = false;
        }
        InitializeLocalGripExchange();
    }

    public void Update(IFramework framework)
    {
        var ctx = _context;
        if (ctx == null || _complete) return;
        if (ctx.StatusIsError) { _complete = true; return; }
        if (!ValidateLocalGripIdentity(ctx)) { _complete = ctx.StatusIsError; return; }
        if (ctx.TerminalReviewRequested)
        {
            _aborted = true;
            _complete = true;
            return;
        }
        if (!_entered && !TryEnterDuty(ctx, framework)) return;
        if (ctx.Duty.StateReadFailed || ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning)
        {
            ResetSummitRetryTiming();
            return;
        }
        ObserveDutyCompletion(ctx);
        bool normalSummit = session.Plan.Mode == FarmingMode.NormalSummit;
        if (normalSummit && ctx.DutyFailureObserved && !session.Plan.RestartSummitAfterFailure)
        {
            ctx.StatusLine = "攻略失败；已禁用失败后重新开始。";
            ctx.StatusIsError = true;
            _complete = true;
            return;
        }
        if (session.Plan.HoldAfterClear && ctx.DutyCompletionObserved &&
            !ctx.DutyFailureObserved && !ctx.TerminalRewardsRequired)
        {
            ctx.EntryReadyForDuty = false;
            ctx.Navigator.CancelAll();
            ctx.StatusLine = "王战已通关；保留副本现场，未退本、未清理存档。";
            _aborted = true;
            _complete = true;
            Service.Log.Info("[Farming] HoldAfterClear: retaining duty and owned save for exit validation");
            return;
        }
        if (ctx.Duty.IsInDuty)
        {
            if (ctx.AttemptAborted)
            {
                _aborted = true;
                if (ctx.TryHoldFailedAttempt(ctx.AttemptAbortReason)) return;
                RequestLeave();
                return;
            }
            if (normalSummit && session.Plan.RestartSummitAfterFailure && !session.Plan.HoldOnFailure &&
                !session.Plan.ContinuesExistingProgress && !ctx.DutyCompletionObserved && !_recoverFailure)
            {
                var player = Service.LocalPlayer;
                if (_summitRetryTiming.ObserveDeath(player?.IsDead == true, Environment.TickCount64))
                {
                    if (!ctx.DutyFailureObserved)
                    {
                        ctx.MarkDutyFailed();
                        ctx.RecordDiagnostic?.Invoke("summit-death-timeout", new { floor = ctx.Duty.Floor, dungeonId = _dungeon.DungeonId });
                    }
                }
                else if (player is not { IsDead: false })
                {
                    ctx.StatusLine = "等待角色复活；持续倒下 30 秒后将退本。";
                    return;
                }
            }
            if (ctx.DutyFailureObserved)
            {
                if (ctx.TryHoldFailedAttempt("攻略失败")) return;
                if (FarmingSessionPolicy.RetriesAfterFailure(session.Plan))
                    _recoverFailure = true;
                RequestLeave();
                return;
            }
            if (session.Plan.ReusesSave && (ctx.Duty.IsBossFloor || ctx.Duty.Floor >= 30 || ctx.HarvestComplete))
            {
                if (!ctx.HarvestComplete)
                {
                    _aborted = true;
                    ctx.AttemptAborted = true;
                    ctx.AttemptAbortReason = "已到存档保护边界；停止速刷，不计完成轮数。";
                }
                else ctx.HarvestComplete = true;
                RequestLeave();
            }
            return;
        }

        if (ctx.TerminalRewardsRequired && ctx.DutyCompletionObserved && !ctx.DutyFailureObserved)
        {
            ctx.StatusLine = ctx.TerminalRoomObserved
                ? "最终奖励房尚未完成验收；FSD 已停止，请检查终局奖励记录。"
                : "尚未观测到最终奖励房；FSD 已停止并保留现场，请检查终局对象与奖励。";
            ctx.StatusIsError = true;
            _complete = true;
            return;
        }
        _exit ??= new(returnToEntrance: true, entranceNpcBaseId: _dungeon.NpcDataId);
        if (!_restDone)
        {
            if (!_exit.IsPrepared) _exit.Prepare(ctx);
            if (_exit.Update() != ExitOutcome.Completed) return;
            _restDone = true;
        }

        // 退本完成後不再等待隊友：等待只保留在啟動後第一次出發前。
        if (normalSummit && ctx.DutyFailureObserved && !session.Plan.ContinuesExistingProgress && !_retryMovementReady)
        {
            _retryMovementReady = _summitRetryTiming.ObserveMovementReady(CanMoveAfterExit(), Environment.TickCount64);
            if (!_retryMovementReady)
            {
                ctx.StatusLine = "已退本，等待角色可移动满 0.5 秒后重试。";
                return;
            }
        }
        _aborted |= ctx.AttemptAborted;
        var result = new FarmingAttemptResult(
            _entryFloor, ctx.DutyCompletionObserved, ctx.DutyFailureObserved, ctx.HarvestComplete, _aborted);
        if (FarmingSessionPolicy.ReachedStopBoundary(session.Plan, result))
        {
            if (!TryPostExitForceDelete(ctx, framework, finalExit: true)) return;
            _aborted = true; // Stop the host before it can construct the next entry attempt.
            _complete = true;
            ctx.StatusLine = $"已通过 {session.Plan.StopAfterFloor} 层；停止并保留存档，等待验收。";
            Service.Log.Info($"[Farming] Progression stop boundary reached: cleared={_entryFloor + 9}, next={_entryFloor + 10}, ownedSlot={session.OwnedSlot}");
            return;
        }
        var decision = _exitDecision ??= FarmingSessionPolicy.Decide(session.Plan, result);
        if (!TryReconcileFailedSave(ctx, result, ref decision)) return;
        if (session.PersistPause is { } persistPause)
        {
            if (!result.DutyCompleted || result.DutyFailed || result.Aborted || decision.Error.Length > 0)
            {
                FinishPause(ctx, "本组未正常通关，没有可续跑的存档。", error: true);
                return;
            }
            if (!decision.CountCycle)
            {
                VerifyPauseSave(ctx, decision.NextFloor, persistPause);
                return;
            }
        }
        if (session.Plan.ReusesSave && (!result.DutyFailed || decision.RecoverFailure))
        {
            _verification ??= new(_dungeon, session.Source.ExpectedFloor ?? 0, prepared: session.Source, verifyOnly: true);
            if (!_verification.IsPrepared) _verification.Prepare(ctx);
            var verification = _verification.Update();
            if (verification.Outcome == EntryOutcome.Pending) return;
            if (verification.Outcome != EntryOutcome.SourceVerified)
            {
                ctx.StatusLine = verification.Reason;
                ctx.StatusIsError = true;
                _complete = true;
                return;
            }
        }
        if (decision.DeleteOwnedSave && !_localDeleteDone)
        {
            if (session.OwnedSlot < 0)
            {
                ctx.StatusLine = "无法识别本任务建立的存档；停止清理。";
                ctx.StatusIsError = true;
                _complete = true;
                return;
            }
            if (_delete == null)
            {
                _delete = new GenericDeleteSaveFlow(_dungeon,
                    session.OwnedSlot, slots => ValidateOwnedSave(slots));
                _delete.Prepare(ctx);
            }
            if (!_delete.Update(framework)) return;
            if (ctx.StatusIsError) { _complete = true; return; }
            session.ConfirmOwnedSaveDeleted();
            _localDeleteDone = true;
        }
        bool finalExit = decision.CountCycle || decision.StopAfterAttempt || decision.Error.Length > 0 ||
            result.DutyFailed || result.Aborted;
        if (!TryPostExitForceDelete(ctx, framework, finalExit)) return;
        if (!TryPostExitGripExchange(ctx, result, framework)) return;
        CountsAsCycle = decision.CountCycle;
        _stopAfterAttempt = decision.StopAfterAttempt;
        _recoverFailure = decision.RecoverFailure;
        session.CompleteAttempt(decision, ctx.HoardDiscoveries);
        if (CountsAsCycle && TaskContinuationPolicy.Dual(session.Plan) && !session.SecondSave)
        {
            if (session.OwnedSlot is < 0 or > 1)
            {
                FinishPause(ctx, "无法确认第一个存档，已停止。", error: true);
                return;
            }
            session.QueueSecondSave(session.OwnedSlot);
        }
        if (session.PersistPause != null)
        {
            FinishPause(ctx, "已完成最终层与收尾，任务已停止。");
            return;
        }
        if (session.Plan.ContinuesExistingProgress && decision.CountCycle)
            ctx.StatusLine = "终局已完成；已保留原存档。";
        else if (decision.Error.Length > 0)
        {
            ctx.StatusLine = ctx.AttemptAbortReason + decision.Error + " FSD 已停止。";
            ctx.StatusIsError = true;
        }
        else
            ctx.StatusLine = decision.RecoverFailure && session.Plan.ReusesSave ? $"攻略失败 {session.Failures} 次；已验证原准备存档，准备重入。"
                : decision.RecoverFailure ? $"攻略失败 {session.Failures} 次；从第 {session.NextFloor} 层{(decision.DeleteOwnedSave ? "重開" : "續打")}。"
                : decision.CountCycle ? "本轮完成；存档收尾已验证。"
                : $"本组通关；将接续 {session.NextFloor} 层。";
        Service.Log.Info($"[Farming] mode={session.Plan.Mode}, entry={_entryFloor}, clear={ctx.DutyCompletionObserved}, failure={ctx.DutyFailureObserved}, harvest={ctx.HarvestComplete}, discoveries={ctx.HoardDiscoveries}, aborted={_aborted}, reason={ctx.AttemptAbortReason}, cycle={CountsAsCycle}, next={session.NextFloor}, deleteOwned={decision.DeleteOwnedSave}, source={session.Source.Description}");
        _complete = true;
    }

    private void VerifyPauseSave(RunContext ctx, int nextFloor, Func<SaveSlotSnapshot, string?> persist)
    {
        if (session.SourceSlot is not { } sourceSlot)
        {
            FinishPause(ctx, "无法辨认本任务的存档槽位。", error: true);
            return;
        }
        if (_verification == null)
        {
            session.Source.ConfigureForEntry(false, nextFloor, sourceSlot, session.Plan.MaxFloor);
            _verification = new(_dungeon, nextFloor, prepared: session.Source, verifyOnly: true);
            _verification.Prepare(ctx);
        }
        var result = _verification.Update();
        if (result.Outcome == EntryOutcome.Pending) return;
        if (result.Outcome != EntryOutcome.SourceVerified || session.Source.Pinned is not { } slot)
        {
            FinishPause(ctx, result.Reason, error: true);
            return;
        }
        var error = persist(slot);
        FinishPause(ctx, error ?? $"已暂停。继续时从第 {nextFloor} 层开始。", error != null);
    }

    private void FinishPause(RunContext ctx, string status, bool error = false)
    {
        _aborted = true;
        _complete = true;
        ctx.StatusLine = status;
        ctx.StatusIsError = error;
        ctx.RecordDiagnostic?.Invoke(error ? "farming-pause-failed" : "farming-pause-complete",
            new { floor = _entryFloor, slot = session.SourceSlot, status });
    }

    private bool TryEnterDuty(RunContext ctx, IFramework framework)
    {
        if (session.ResumeCharacter is { } character && Service.PlayerState.ContentId != character)
        {
            ctx.StatusLine = "继续期间角色已变更，请使用暂停时的角色重试。";
            ctx.StatusIsError = true;
            return false;
        }

        if (_freeSaveSlot is { } cleanup)
        {
            if (Environment.TickCount64 - _freeSaveSlotStartedAt >= 45_000)
            {
                ctx.StatusLine = "清理存档超时，未继续入场。";
                ctx.StatusIsError = true;
                return false;
            }
            if (!cleanup.Update(framework) || ctx.StatusIsError)
                return false;
            _freeSaveSlot = null;
            _entry = new(_dungeon, session.NextFloor, preferredSlot: cleanup.SlotIndex);
            _entry.Prepare(ctx);
        }

        // 啟動後第一次出發前：隊長原地等隊友準備；已在副本內（現場接續）不等待。
        if (!_startPartyHoldDone && !ctx.Duty.IsInDuty)
        {
            if (HoldsForPartyReady(ctx)) return false;
            _startPartyHoldDone = true;
        }

        // An entry controller owns its selected source and UI confirmation.
        // Do not bypass it by attaching when its own entry arrives in-game.
        if (_entry == null)
        {
            var facts = new FarmingEntryFacts(
                !ctx.Duty.StateReadFailed && !ctx.Duty.IsTransitioning && !DutyState.IsClientTransitioning,
                ctx.Duty.IsInDuty, ctx.Duty.DungeonId, ctx.Duty.Floor);
            var decision = FarmingEntryPolicy.Decide(facts, _dungeon.DutyDungeonId, session.NextFloor, session.OwnedSlot);
            if (decision.Action == FarmingEntryAction.Wait)
            {
                _entranceTravel?.Suspend();
                if (_entranceTravel == null) ctx.StatusLine = decision.Reason;
                return false;
            }
            if (FarmingEntryPolicy.NeedsTravel(decision.Action, _dungeon.AetheryteId,
                session.PendingSecondSlot.HasValue && _secondReader != null, _gripFlow != null))
            {
                _entranceTravel ??= new(_dungeon, ctx);
                if (!_entranceTravel.Update()) return false;
                _entranceTravel.Dispose();
                _entranceTravel = null;
            }

            if (decision.Action == FarmingEntryAction.Enter)
            {
                if (session.PendingSecondSlot.HasValue && !PrepareSecondSave(ctx, framework)) return false;
                bool returningFromExchange = _gripFlow != null;
                if (!TryInitialGripExchange(ctx, framework)) return false;
                // The exchange NPC may be outside the entry NPC's interaction range.
                if (returningFromExchange) return false;
            }

            ctx.RecordDiagnostic?.Invoke("farming-entry-observed", new
            {
                action = decision.Action.ToString(), facts, expectedDungeon = _dungeon.DutyDungeonId,
                entryFloor = session.NextFloor, ownedSlot = session.OwnedSlot
            });
            if (decision.Action == FarmingEntryAction.Conflict)
            {
                ctx.StatusLine = decision.Reason;
                ctx.StatusIsError = true;
                return false;
            }
            if (decision.Action == FarmingEntryAction.Attach)
            {
                if (session.ConfirmResume != null)
                {
                    ctx.StatusLine = "继续前须在副本外验证原存档。";
                    ctx.StatusIsError = true;
                    return false;
                }
                if (ctx.Duty.DungeonId == 3) ctx.AttachedOrthosFloor = ctx.Duty.Floor;
                BeginDuty(ctx, session.NextFloor);
                ctx.PreparedSaveDescription = $"原副本接续，存档 {session.OwnedSlot + 1}，起点 {_entryFloor} 层";
                ctx.StatusLine = $"原副本接续：第 {ctx.Duty.Floor} 层。";
                Service.Log.Info($"[Farming] Resumed existing duty: floor={ctx.Duty.Floor}, entryFloor={_entryFloor}, ownedSlot={session.OwnedSlot}, holdOnFailure={session.Plan.HoldOnFailure}");
                return true;
            }
            if (session.Plan.ContinuesExistingProgress && session.SourceSlot == null)
            {
                ctx.StatusLine = "无法辨认原存档槽位，请由游戏界面确认存档。";
                ctx.StatusIsError = true;
                return false;
            }
            if (session.Plan.SaveUse == SaveUse.Create && !session.Plan.ReusesSave && !_forceDeleteDone &&
                session.OwnedSlot < 0 && session.SourceSlot == null &&
                ctx.Configuration.Farming.AutoDeleteSaveWhenFull &&
                ctx.Configuration.Farming.ForceDeleteSlotOnEntry && !ctx.Duty.IsInDuty)
            {
                if (_forceDelete == null)
                {
                    _forceDelete = new GenericDeleteSaveFlow(_dungeon,
                        ctx.Configuration.Farming.FullSaveDeletionSlot is 0 ? 0 : 1);
                    _forceDelete.Prepare(ctx);
                }
                if (!_forceDelete.Update(framework)) return false;
                if (ctx.StatusIsError) return false;
                _forceDelete = null;
                _forceDeleteDone = true;
                ctx.StatusLine = "已强制删除所选存档槽，继续入场。";
            }
            if (session.Plan.SaveUse == SaveUse.Prepared || session.SourceSlot.HasValue)
            {
                var source = session.PrepareSource();
                _entry = new(_dungeon, source.ExpectedFloor ?? 0, prepared: source);
            }
            else
            {
                _creatingSave = true;
                _entry = new(_dungeon, session.NextFloor, preferredSlot: session.RequiredEmptySlot ?? 0,
                    replacementSlot: session.RequiredEmptySlot.HasValue ? null
                        : ctx.Configuration.Farming.AutoDeleteSaveWhenFull
                            ? (ctx.Configuration.Farming.FullSaveDeletionSlot == 0 ? 0 : 1) : null,
                    strictSlot: session.RequiredEmptySlot.HasValue);
            }
            _entry.Prepare(ctx);
        }
        var entry = _entry.Update();
        if (entry.Outcome == EntryOutcome.SaveSlotsFull && _entry.ReplacementCandidate is { } candidate)
        {
            if (session.IsPausedSlotProtected?.Invoke(candidate.Index) == true)
            {
                ctx.StatusLine = $"第 {candidate.Index + 1} 槽是可继续的暂停存档，无法自动清理。";
                ctx.StatusIsError = true;
                return false;
            }
            _entry.Dispose();
            _entry = null;
            _freeSaveSlotStartedAt = Environment.TickCount64;
            _freeSaveSlot = new(_dungeon, candidate.Index, slots =>
                session.IsPausedSlotProtected?.Invoke(candidate.Index) != true &&
                SaveSlotReplacementPolicy.IsStillEligible(slots, candidate)
                    ? null
                    : "存档列表已变更，已停止自动清理。");
            _freeSaveSlot.Prepare(ctx);
            return false;
        }
        if (entry.Outcome == EntryOutcome.SourceConflict)
            session.RejectResumeSource?.Invoke(entry.Reason);
        if (entry.Outcome != EntryOutcome.Entered) return false;
        if (ctx.Duty.DungeonId != _dungeon.DutyDungeonId || ctx.Duty.Floor != entry.Floor)
        {
            ctx.StatusLine = "入场深层迷宫／楼层与来源不符；请手动退本并检查存档。";
            ctx.StatusIsError = true;
            return false;
        }
        if (_creatingSave && !session.BindCreatedSave(entry.Slot))
        {
            ctx.StatusLine = "入场来源未由本任务建立；停止自动化，请手动退本。";
            ctx.StatusIsError = true;
            return false;
        }
        if (session.Plan.ContinuesExistingProgress && session.OwnedSlot < 0 && !session.BindContinuationSave())
        {
            ctx.StatusLine = "接续存档未通过槽位验证；停止自动化，请检查存档。";
            ctx.StatusIsError = true;
            return false;
        }
        if (session.ConfirmResume is { } confirmResume)
        {
            if (confirmResume() is { } error)
            {
                ctx.StatusLine = error;
                ctx.StatusIsError = true;
                return false;
            }
            session.MarkResumed();
        }
        if (session.SecondSave) session.Source.ReleaseCheckpointPin();
        BeginDuty(ctx, entry.Floor);
        return true;
    }

    private void BeginDuty(RunContext ctx, int entryFloor)
    {
        _entryFloor = entryFloor;
        _entered = true;
        // The final set includes the reward room even on the first visit,
        // before its altar or coffer has been observed. A boss completion
        // signal alone cannot authorize leaving this set.
        ctx.TerminalRewardsRequired = entryFloor + 9 == session.Plan.MaxFloor;
        ctx.EntryReadyForDuty = true;
    }

    private static unsafe bool CanMoveAfterExit()
    {
        var conditions = Service.Condition;
        if (Service.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            conditions.IsOccupiedInEvent || conditions.IsCasting ||
            conditions[ConditionFlag.InCombat] || DirectMovementController.ObservedInputAllowed == false)
            return false;

        var walk = PlayerMoveControllerWalk.Instance();
        return walk != null && !walk->IsMovementInputLocked;
    }

    private void ObserveDutyCompletion(RunContext ctx)
    {
        // This result can predate FSD attachment. Use the same current evidence
        // for normal entry and attachment, then retain it through exit/cleanup.
        if (ctx.DutyCompletionObserved || ctx.DutyFailureObserved || !ctx.Duty.IsInDuty ||
            ctx.Duty.DungeonId != _dungeon.DutyDungeonId || ctx.Duty.Floor < _entryFloor ||
            ctx.Duty.Floor >= _entryFloor + 10 || !ctx.Duty.IsBossFloor || !ctx.Duty.PassageOpen ||
            Service.DutyState.IsDutyStarted ||
            Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] ||
            Service.LocalPlayer is not { IsDead: false }) return;
        ctx.MarkDutyCompleted();
        ctx.RecordDiagnostic?.Invoke("observed-completed-duty", new
        {
            floor = ctx.Duty.Floor, passageOpen = ctx.Duty.PassageOpen, ownedSlot = session.OwnedSlot
        });
    }

    internal FarmingSession Session => session;
    private static string DungeonShortLabel(uint dungeonId) => dungeonId switch
    {
        1 => "死宫",
        2 => "天宫",
        3 => "EO",
        _ => "PT"
    };
    private string? ValidateOwnedSave(IReadOnlyList<SaveSlotSnapshot> slots) =>
        OwnedSavePolicy.ValidateForDeletion(slots, session.OwnedSlot, _entryFloor, session.Source.Pinned);
    private void RequestLeave() => _context?.RunOptions.Update(o => o.LeaveMode = LeaveMode.Immediate);

    // 多人組隊的隊長在出發前先原地等隊友：啟動後第一次入場、以及每次退本後接近入口 NPC 之前各等一次。
    // 單人、非隊長、設定為 0 秒時整段跳過，行為与原本完全一致。
    private bool HoldsForPartyReady(RunContext ctx)
    {
        int waitSeconds = ctx.Configuration.Farming.LeaderPartyWaitSeconds;
        if (!PartyEntryWaitPolicy.HoldsBeforeDeparture(PartyEntryRole.Members, PartyEntryRole.SelfIsLeader, waitSeconds))
        {
            _leaderPartyHoldStartedAt = 0;
            return false;
        }
        long now = Environment.TickCount64;
        if (_leaderPartyHoldStartedAt == 0) _leaderPartyHoldStartedAt = now;
        long elapsed = now - _leaderPartyHoldStartedAt;
        if (elapsed >= waitSeconds * 1000L)
        {
            _leaderPartyHoldStartedAt = 0;
            return false;
        }
        int remaining = waitSeconds - (int)(elapsed / 1000L);
        ctx.StatusLine = PartyEntryWaitPolicy.PartyReadyCountdown(remaining < 1 ? 1 : remaining);
        ctx.StatusIsError = false;
        return true;
    }
    private bool TryPostExitForceDelete(RunContext ctx, IFramework framework, bool finalExit)
    {
        if (!finalExit || _postExitDeleteDone) return true;
        var farming = ctx.Configuration.Farming;
        if (!farming.AutoDeleteSaveWhenFull || !farming.ForceDeleteSlotOnEntry) return true;
        int slot = farming.FullSaveDeletionSlot is 0 ? 0 : 1;
        if (_localDeleteDone && session.OwnedSlot == slot)
        {
            _postExitDeleteDone = true;
            return true;
        }
        if (_postExitDelete == null)
        {
            _postExitDelete = new GenericDeleteSaveFlow(_dungeon, slot);
            _postExitDelete.Prepare(ctx);
        }
        if (!_postExitDelete.Update(framework)) return false;
        if (ctx.StatusIsError) { _complete = true; return false; }
        _postExitDelete = null;
        _postExitDeleteDone = true;
        return true;
    }

    public void Dispose()
    {
        _entranceTravel?.Dispose();
        _entry?.Dispose();
        _forceDelete = null;
        _postExitDelete = null;
        _verification?.Dispose();
        _failureVerification?.Dispose();
        _secondReader?.Dispose();
        _secondDelete = null;
        _exit?.Dispose();
        _gripFlow?.Dispose();
        _context = null;
    }
}
