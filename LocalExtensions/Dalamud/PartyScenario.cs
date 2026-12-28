using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using global::Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed record PartySeat(ulong Id, string Name, uint World, bool Leader);
internal readonly record struct PartyMemberView(ulong Id, string Name, uint World, bool Leader,
    IBattleChara? Actor, uint CurrentHp, uint MaxHp, Vector3 Position, ulong EntityId);

internal static class PartyRoster
{
    internal static bool IsAlliance { get; private set; }

    // Dalamud IPartyList is empty for cross-realm parties. Read the local
    // InfoProxyCrossRealm group then match live players for HP/target data.
    internal static PartyMemberView[] Members()
    {
        if (TryReadCrossRealm(out var members)) return members;
        var list = Service.PartyList;
        IsAlliance = list.IsAlliance;
        var result = new List<PartyMemberView>(list.Length);
        for (int i = 0; i < list.Length; i++)
        {
            var member = list[i];
            if (member == null) continue;
            result.Add(new((ulong)member.ContentId, member.Name.TextValue, member.World.RowId,
                i == list.PartyLeaderIndex, member.GameObject as IBattleChara,
                member.CurrentHP, member.MaxHP, member.Position, member.EntityId));
        }
        return result.ToArray();
    }

    private static unsafe bool TryReadCrossRealm(out PartyMemberView[] members)
    {
        members = [];
        try
        {
            var cross = InfoProxyCrossRealm.Instance();
            if (cross == null || !(cross->IsInCrossRealmParty || cross->IsCrossRealm)) return false;
            IsAlliance = cross->IsInAllianceRaid;
            int groupIndex = cross->LocalPlayerGroupIndex;
            var groups = cross->CrossRealmGroups;
            if (groupIndex < 0 || groupIndex >= groups.Length) return false;
            ref var group = ref groups[groupIndex];
            int count = Math.Min((int)group.GroupMemberCount, 8);
            if (count == 0) return false;
            var result = new List<PartyMemberView>(count);
            for (int i = 0; i < count; i++)
            {
                ref var member = ref group.GroupMembers[i];
                if (member.ContentId == 0) continue;
                string name = member.NameString;
                if (string.IsNullOrWhiteSpace(name))
                {
                    var raw = member.Name;
                    name = System.Text.Encoding.UTF8.GetString(raw).TrimEnd('\0');
                }
                if (string.IsNullOrWhiteSpace(name)) continue;
                uint world = (uint)(ushort)member.HomeWorld;
                var actor = FindActor(name);
                result.Add(new(member.ContentId, name, world, member.IsPartyLeader, actor,
                    actor?.CurrentHp ?? 0, actor?.MaxHp ?? 0, actor?.Position ?? Vector3.Zero,
                    actor?.GameObjectId ?? member.EntityId));
            }
            if (result.Count == 0) return false;
            members = result.ToArray();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IBattleChara? FindActor(string name)
    {
        foreach (var obj in Service.GameObjects)
            if (obj is IPlayerCharacter pc && pc.Name.TextValue == name) return pc;
        return null;
    }

    internal static PartySeat[] Read()
    {
        var members = Members();
        if (IsAlliance || members.Length is < 2 or > 4) return [];
        var seats = new List<PartySeat>(members.Length);
        foreach (var member in members)
        {
            if (member.Id == 0 || string.IsNullOrEmpty(member.Name)) return [];
            seats.Add(new(member.Id, member.Name, member.World, member.Leader));
        }
        return seats.OrderBy(x => x.Id).ToArray();
    }
    // During split zoning the client may report a subset of the original
    // party, even with a temporary local leader. Never use a subset to start.
    internal static bool PartialDuringReturn(PartySeat[] expected, PartySeat[] seen) =>
        (seen.Length < expected.Length || !seen.Any(member => member.Leader)) &&
        seen.All(member => expected.Any(original => original.Id == member.Id));

    internal static string Key(PartySeat[] seats) => PartyPolicy.Fingerprint(seats.Select(x => x.Id));
}

// Each successful group gets a fresh host context. No deletion or solo retry path.
internal sealed partial class PartyScenario(FarmingPlan plan, int group, PartySeat[] seats, int self,
    PartyPolicy policy, Action<string> report, PartyDispatch task, AetherpoolTracker? gripTracker = null) : IScenario
{
    private readonly AetherpoolTracker? _gripTracker = gripTracker;
    internal static PartyScenario? Current { get; private set; }
    internal readonly PartyPause Pause = new();
    internal string State { get; private set; } = "等待楼层";
    internal int Floor { get; private set; }
    private int ActiveCaller => PartyCooperation.Caller(policy, liveMask);
    internal bool FocusFollower => policy.Focus(Floor) && self != ActiveCaller && !Rescuing;
    internal bool Rescuing { get; private set; }
    internal bool BlockPassage => Rescuing && context?.Duty.IsBossFloor == false;
    internal ulong FocusTarget { get; private set; }
    internal Vector3? CallerPosition { get; private set; }
    internal bool SharedItems => self == ActiveCaller;
    internal bool MayUse(uint slot)
    {
        if (slot is FloorInitPlanner.IntuitionPomanderSlotIndex or FloorInitPlanner.SightPomanderSlotIndex &&
            DigBoard is { Target: >= 0 } or { Resolved: true }) return false;
        return slot is FloorInitPlanner.StrengthPomanderSlotIndex or FloorInitPlanner.SteelPomanderSlotIndex
            ? policy.CanUse(self, slot) : SharedItems;
    }
    internal bool Owns(int room) => !policy.Divide || room < 0 ||
        (DigBoard?.Owner(room) is >= 0 and var owner ? owner : policy.Owner(Floor, room, liveMask)) == self;
    internal int SearchPenalty(int room) => Owns(room) ? 0 : 2;
    private bool moduleHeld;
    internal bool NormalPartyNavigation => ControllerReady && !Rescuing && Floor > 0 &&
        context?.Duty.IsBossFloor == false && !Returning;
    internal bool Held => moduleHeld || context?.EntryReadyForDuty != true;
    internal void UpdateHeldMechanics()
    {
    }
    internal bool Matches(PartyDispatch owner) => ReferenceEquals(task, owner) && ControllerReady;
    private bool ControllerReady => entered && !Held && !IsComplete && !task.Cancelled && task.Released &&
        context is { DutyFailureObserved: false, AttemptAborted: false, StatusIsError: false,
            Duty: { IsInDuty: true, IsTransitioning: false, StateReadFailed: false } } &&
        context.Duty.DungeonId == plan.DungeonId && context.Duty.Floor == Floor;
    internal static bool AllowsController(bool sharedItem = false) => Current is { } team
        ? team.ControllerReady &&
            (!sharedItem || team.SharedItems && !team.Rescuing)
        : Service.PartyList.Length <= 1;
    internal bool Returning => entered && context is { DutyCompletionObserved: true, DutyFailureObserved: false,
        TerminalRewardsRequired: false, AttemptAborted: false, StatusIsError: false };
    internal bool Travelling => entry != null || exit != null || rescueOwnsMovement ||
        _saveDelete != null || _fullCleanup != null || _preDelete != null || _cycleGrip != null;
    private DungeonEntryController? entry;
    private DungeonExitController? exit;
    private GenericDeleteSaveFlow? _saveDelete;
    private GenericDeleteSaveFlow? _fullCleanup;
    private GenericDeleteSaveFlow? _preDelete;
    private AetherpoolGripExchangeFlow? _cycleGrip;
    private bool _deletingSave, _preDeleteSent, _cycleGripChecked;
    private int? _pendingForceExitSlot;
    private bool _forceExitOnlyStop;
    private int _preferredSlot = 0;
    private long _preDeleteWaitAt;
    private bool entered;
    private readonly PartyEntryGuard followerEntry = new();
    private readonly PartyObservationGrace observation = new();
    private string? entryRevision;
    private long nextEntryAction;
    private long nextRead;
    private int liveMask;
    private RunContext? context;
    private long unavailableSince, floorLoadedAt;
    private long? clearedAt;
    private bool disposed;
    private int reportedPassage;

    internal void WaitingAtPassage(int floor)
    {
        if (context == null || Floor != floor || Held || IsComplete || Rescuing) return;
        State = context.StatusLine = $"第 {floor} 层 · 已到传送点，等待全队集合与换层";
        if (reportedPassage == floor) return;
        reportedPassage = floor;
        context.RecordDiagnostic?.Invoke("party-passage-wait", new { floor, self, participants = policy.Participants });
    }

    public string Name => "组队协作（测试）";
    public bool IsComplete { get; private set; }
    public bool ShouldLoop => false;
    public bool CountsAsCycle => false;
    public bool RequiresDutyCompletionEvent => false;
    public void Initialize(RunContext ctx)
    {
        if (Current != null) throw new InvalidOperationException("Duplicate party session");
        context = ctx;
        Current = this;
        ctx.ResetAttemptState();
        ctx.FarmingPlan = plan;
        ctx.EntryReadyForDuty = false;
        ctx.RunOptions.Set(new RunOptions { OpenGold = plan.OpenGold, OpenSilver = plan.OpenSilver,
            OpenBronze = plan.OpenBronze, BandedEnabled = task.Order.Dig,
            HarvestChestsRequired = policy.Divide && policy.Chests != 0, LeaveMode = LeaveMode.AfterFinishDungeon,
            RequireValidatedAbandonPrompt = true });
        ctx.TerminalRewardsRequired = group == plan.TerminalEntryFloor &&
            TerminalRewardExitPolicy.TryGetExitBaseId(plan.DungeonId, plan.MaxFloor, out _);
    }

    private unsafe bool Enter(RunContext ctx, IFramework framework)
    {
        if (!task.Released)
        { Hold("等待队员就绪或解除暂停"); return false; }
        if (task.Attach) return true;
        if (!DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon))
        { Hold("无法识别入口", true); return false; }
        if (_fullCleanup != null)
        {
            if (!_fullCleanup.Update(framework)) return false;
            if (ctx.StatusIsError) { _fullCleanup = null; Hold("自动清理存档失败，已停止。", true); return false; }
            _fullCleanup = null;
            nextRead = 0;
            entryRevision = null;
            Hold("已清理所选槽位，继续入场。");
            return false;
        }
        if (!task.Prepared && task.Order.Mode == 0)
        {
            if (!_preDeleteSent)
            {
                if (ctx.Configuration.Farming.PartyAutoDeleteSaveWhenFull &&
                    ctx.Configuration.Farming.PartyForceDeleteSlotOnEntry)
                {
                    int forceSlot = ctx.Configuration.Farming.PartyFullSaveDeletionSlot is 0 ? 0 : 1;
                    if (_preDelete == null)
                    {
                        _preDelete = new GenericDeleteSaveFlow(dungeon, forceSlot);
                        _preDelete.Prepare(ctx);
                    }
                    if (_preDelete.Update(framework))
                    {
                        if (ctx.StatusIsError) { _preDelete = null; Hold("强制删档失败，已停止。", true); return false; }
                        _preDelete = null;
                        ctx.StatusLine = $"已强制删除存档 {forceSlot + 1} 槽。";
                    }
                    else return false;
                }
                _preDeleteSent = true;
                task.PreDeletedMask |= 1 << self;
                if (!task.Captain) task.Send($"{PartyOrder.Prefix} {task.Order.Id} PRE {task.Group}");
            }
            if (task.Captain)
            {
                int participants = task.Order.Policy.Participants;
                if ((task.PreDeletedMask & participants) != participants)
                {
                    if (_preDeleteWaitAt == 0) _preDeleteWaitAt = Environment.TickCount64;
                    if (Environment.TickCount64 - _preDeleteWaitAt > 60000)
                    { Hold("等待队员完成入场前删档超时，已停止。", true); return false; }
                    Hold($"等待队员完成入场前准备 ({System.Numerics.BitOperations.PopCount((uint)(task.PreDeletedMask & participants))}/{System.Numerics.BitOperations.PopCount((uint)participants)})");
                    return false;
                }
            }
        }
        if (task.Captain)
        {
            task.Waiting = false;
            if (entry == null)
            {
                entry = new(dungeon, group, preferredSlot: _preferredSlot,
                    prepared: task.EntrySource(plan.MaxFloor),
                    replacementSlot: !task.Prepared && ctx.Configuration.Farming.PartyAutoDeleteSaveWhenFull
                        ? (ctx.Configuration.Farming.PartyFullSaveDeletionSlot is 0 ? 0 : 1) : null);
                entry.Prepare(ctx);
            }
            var result = entry.Update();
            State = ctx.StatusLine ?? "等待入场";
            if (result.Outcome == EntryOutcome.Pending) return false;
            if (result.Outcome == EntryOutcome.SaveSlotsFull && !task.Prepared &&
                ctx.Configuration.Farming.PartyAutoDeleteSaveWhenFull &&
                entry.ReplacementCandidate is { } candidate)
            {
                entry.Dispose();
                entry = null;
                _preferredSlot = candidate.Index;
                _fullCleanup = new GenericDeleteSaveFlow(dungeon, candidate.Index,
                    slots => SaveSlotReplacementPolicy.IsStillEligible(slots, candidate) ? null : "存档列表已变更，已停止自动清理。");
                _fullCleanup.Prepare(ctx);
                Hold("存档已满，正在清理所选槽位");
                return false;
            }
            if (result.Outcome == EntryOutcome.SourceConflict && task.Prepared)
            {
                Hold(result.Reason, true);
                Service.Chat.Print($"[NF3] 组队入场停止。{State}");
                return false;
            }
            if (result.Outcome != EntryOutcome.Entered) { Hold(result.Reason, true); return false; }
            if (result.Slot >= 0) task.Slot = result.Slot;
            entry.Dispose();
            entry = null;
            return true;
        }
        if (ctx.Duty.IsInDuty) return ctx.Duty.Floor > 0;
        Hold("等待队长申请入场");
        long now = Environment.TickCount64;
        if (now < nextRead) return false;
        nextRead = now + 250;
        var text = PtEntryText.ForDungeon(plan.DungeonId);
        var ui = EntryUiReader.Read(text, group);
        if (followerEntry.Expired(now, ui.QueuePending && ui.QueueMatches))
        { Hold("组队入场申请长时间无响应，已停止并保留存档。", true); return false; }
        if (followerEntry.Blocks(ui.Kind)) return false;
        if (entryRevision != ui.Revision)
        {
            entryRevision = ui.Revision;
            nextEntryAction = now + 200;
            return false;
        }
        if (now < nextEntryAction || ui.ConfirmDisabled || ui.QueuePending && !ui.QueueMatches) return false;
        nextEntryAction = now + 1600;
        if (ui.Kind == EntryUiKind.DutyConfirmation && ui.QueueMatches)
        {
            if (DeepDungeonUi.ClickCommenceButton()) followerEntry.Sent(EntryAction.Commence, now);
            return false;
        }
        if (ui.QueuePending || ui.Address == 0 || EntryUiReader.Read(text, group).Revision != ui.Revision) return false;
        // Followers never initiate NPC interaction, alter another save or choose a random party.
        if (ui.Kind == EntryUiKind.ReadSaves && ui.Slots != null)
        {
            if (!PartyCooperation.TryPartySlot(ui.Slots, task.Prepared, group, task.Slot, plan.MaxFloor, out var slot, out var error))
            {
                if (!task.Prepared && ctx.Configuration.Farming.PartyAutoDeleteSaveWhenFull)
                {
                    int cleanSlot = ctx.Configuration.Farming.PartyFullSaveDeletionSlot is 0 ? 0 : 1;
                    if (ui.Slots.Any(x => x.Index == cleanSlot && !x.Empty))
                    {
                        DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
                        _fullCleanup = new GenericDeleteSaveFlow(dungeon, cleanSlot);
                        _fullCleanup.Prepare(ctx);
                        State = "存档已满，正在清理所选槽位";
                        return false;
                    }
                }
                task.EndFailure = "SAVE";
                Hold(error, true);
                Service.Chat.Print($"[NF3] 组队入场停止。{State}");
                return false;
            }
            if (DeepDungeonUi.ClickSaveSlotForEntry(slot.Index))
            {
                task.Slot = slot.Index;
                followerEntry.Sent(EntryAction.SelectSave, now);
            }
        }
        else if (ui.Kind == EntryUiKind.PartyChoice && !task.Prepared && task.Slot.HasValue)
        {
            if (EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text["ENTER_MENU_FIXED"])) followerEntry.Sent(EntryAction.SelectFixedParty, now);
        }
        else if (ui.Kind == EntryUiKind.FloorChoice && !task.Prepared && task.Slot.HasValue && text.SupportsStartFloor(group))
        {
            if (EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text.FloorLabel(group))) followerEntry.Sent(EntryAction.SelectFloor, now);
        }
        else if (ui.Kind == EntryUiKind.FixedPartyConfirmation && !task.Prepared && task.Slot.HasValue)
        {
            if (DeepDungeonUi.Fire((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address, 0))
                followerEntry.Sent(EntryAction.Confirm, now);
        }
        return false;
    }

    private void Finish(RunContext ctx)
    {
        ctx.EntryReadyForDuty = false;
        if (ctx.TerminalRewardsRequired || !DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon))
        { Hold("终局奖励或出口未确认，保留现场。", true); return; }
        if (exit == null)
        {
            StopRescueMovement();
            ctx.Navigator.CancelAll();
            ctx.CombatAssist.Suspend();
            exit = new(returnToEntrance: true, entranceNpcBaseId: dungeon.NpcDataId);
            exit.Prepare(ctx);
            ctx.RecordDiagnostic?.Invoke("party-return-start", new { group, Floor, task.Captain, ctx.Duty.IsInDuty });
        }
        if (exit.Update() != ExitOutcome.Completed)
        { State = ctx.StatusLine ?? "等待退本"; return; }
        bool cycleDelete = task.FinalGroup && task.Order.DeleteSave;
        bool forceExitDelete = task.FinalGroup && ctx.Configuration.Farming.PartyAutoDeleteSaveWhenFull &&
            ctx.Configuration.Farming.PartyForceDeleteSlotOnEntry;
        if (cycleDelete || forceExitDelete)
        {
            int slot = -1;
            if (cycleDelete)
            {
                if (task.Slot is >= 0 and <= 1) slot = task.Slot.Value;
                else
                {
                    // Attach mode (started inside the duty) or a lost entry
                    // record has no bound slot; use the configured local delete
                    // slot instead of stopping the loop.
                    slot = ctx.Configuration.Farming.PartyFullSaveDeletionSlot is 0 ? 0 : 1;
                    task.Slot = slot;
                    Service.Log.Info($"[FSD] Party finish slot unknown; fallback to configured delete slot {slot + 1}.");
                }
            }
            int forceSlot = forceExitDelete
                ? (ctx.Configuration.Farming.PartyFullSaveDeletionSlot is 0 ? 0 : 1) : -1;
            _deletingSave = true;
            if (cycleDelete)
            {
                _saveDelete = new GenericDeleteSaveFlow(dungeon, slot);
                if (forceExitDelete && forceSlot != slot) _pendingForceExitSlot = forceSlot;
            }
            else
            {
                _saveDelete = new GenericDeleteSaveFlow(dungeon, forceSlot);
                _forceExitOnlyStop = true;
            }
            _saveDelete.Prepare(ctx);
            State = ctx.StatusLine = cycleDelete
                ? $"本轮已通关，正在自动删除存档 {slot + 1} 槽。"
                : $"已退出副本，正在强制删除所选存档 {forceSlot + 1} 槽。";
            return;
        }
        task.Completed = true;
        ctx.RecordDiagnostic?.Invoke("party-return-complete", new { group, Floor, task.Captain, ctx.Duty.IsInDuty });
        Hold("本组已通关并返回入口，存档保留。", true);
    }

    private void UpdateSaveDelete(RunContext ctx, IFramework framework)
    {
        if (_saveDelete != null)
        {
            if (!_saveDelete.Update(framework)) return;
            if (ctx.StatusIsError)
            {
                _saveDelete = null;
                _deletingSave = false;
                task.EndFailure = "SAVE";
                Hold("自动删档失败，已停止并保留存档。", true);
                return;
            }
            _saveDelete = null;
            _deletingSave = false;
            ctx.RecordDiagnostic?.Invoke("party-save-deleted", new { group, Floor, slot = task.Slot });
        }
        if (_pendingForceExitSlot is { } forceSlot)
        {
            _pendingForceExitSlot = null;
            if (!DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var forceDungeon))
            {
                task.EndFailure = "SAVE";
                Hold("无法识别入口，已停止强制删档。", true);
                return;
            }
            _saveDelete = new GenericDeleteSaveFlow(forceDungeon, forceSlot);
            _saveDelete.Prepare(ctx);
            State = ctx.StatusLine = $"已退出副本，正在强制删除所选存档 {forceSlot + 1} 槽。";
            return;
        }
        if (_forceExitOnlyStop)
        {
            _forceExitOnlyStop = false;
            task.Completed = true;
            task.LocalCycleDeleteDone = true;
            task.DeletedMask |= 1 << self;
            ctx.RecordDiagnostic?.Invoke("party-force-exit-delete-complete", new { group, Floor });
            ctx.StatusLine = "已退出副本并强制删除所选存档。";
            Hold("已退出副本并强制删除所选存档。", true);
            return;
        }
        if (_cycleGrip == null && !_cycleGripChecked)
        {
            _cycleGripChecked = true;
            if (ctx.Configuration.Farming.GripExchange?.EnabledForParty == true && _gripTracker != null &&
                AetherpoolExchangePolicy.GetDungeon(plan.DungeonId) is { } dungeon &&
                _gripTracker.TryGet(dungeon.DungeonId, out var state))
            {
                var options = ctx.Configuration.Farming.GripExchange.ToOptions();
                int count = AetherpoolExchangePolicy.ComputePlannedExchanges(state.Weapon, state.Armor, options, dungeon.Reserve);
                if (count > 0)
                {
                    _cycleGrip = new AetherpoolGripExchangeFlow(dungeon, count, _gripTracker);
                    _cycleGrip.Prepare(ctx);
                    State = ctx.StatusLine = $"删档完成，正在兑换聚魔柄（{count} 次）。";
                    return;
                }
            }
        }
        if (_cycleGrip != null)
        {
            if (!_cycleGrip.Update(framework)) return;
            _cycleGrip.Dispose();
            _cycleGrip = null;
            if (ctx.StatusIsError)
            {
                task.EndFailure = "GRIP";
                Hold("聚魔柄兑换失败，已停止并保留存档。", true);
                return;
            }
            ctx.RecordDiagnostic?.Invoke("party-grip-exchange-complete", new { group, Floor, plan.DungeonId });
        }
        task.Completed = true;
        task.LocalCycleDeleteDone = true;
        task.DeletedMask |= 1 << self;
        if (!task.Captain) task.Send($"{PartyOrder.Prefix} {task.Order.Id} READY {task.Group}");
        ctx.StatusLine = "本轮已完成，删档与聚魔柄处理完毕。";
        Hold("本轮已通关，删档与聚魔柄处理完毕。", true);
    }

    private bool ObserveRoster(out bool casualty)
    {
        var party = PartyRoster.Members();
        casualty = false;
        int seen = 0, alive = 0;
        FocusTarget = 0;
        CallerPosition = null;
        if (PartyRoster.IsAlliance || party.Length != seats.Length) return false;
        foreach (var member in party)
        {
            if (member.MaxHp == 0 || member.Actor == null) return false;
            int slot = Array.FindIndex(seats, seat => seat.Id == member.Id);
            if (slot < 0 || (seen & (1 << slot)) != 0 || member.Leader != seats[slot].Leader) return false;
            seen |= 1 << slot;
            if (member.CurrentHp > 0) alive |= 1 << slot;
        }
        liveMask = alive;
        casualty = seen != alive;
        foreach (var member in party)
        {
            if (ActiveCaller < 0 || member.Id != seats[ActiveCaller].Id) continue;
            var pos = member.Actor?.Position ?? member.Position;
            if (pos != Vector3.Zero && float.IsFinite(pos.X) && float.IsFinite(pos.Y) && float.IsFinite(pos.Z))
                CallerPosition = pos;
            if (member.Actor is IBattleChara caller &&
                Service.GameObjects.SearchById(caller.TargetObjectId) is IBattleNpc { IsTargetable: true,
                    IsDead: false, CurrentHp: > 0 } target &&
                (global::Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind)target.SubKind ==
                    global::Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind.Combatant)
                FocusTarget = target.GameObjectId;
        }
        return true;
    }

    private void Hold(string message, bool stop = false)
    {
        State = message;
        context!.StatusLine = message;
        context.EntryReadyForDuty = false;
        if (stop)
        {
            if (!task.Completed) task.EndFailure ??= entered ? "HALT" : "ENTRY";
            IsComplete = true;
            report(message);
        }
    }

    public void Update(IFramework framework)
    {
        var ctx = context!;
        moduleHeld = false;
        if (IsComplete) return;
        if (_deletingSave || _saveDelete != null || _cycleGrip != null) { UpdateSaveDelete(ctx, framework); return; }
        if (ctx.DutyFailureObserved && !ctx.StatusIsError && entered) { HandleWipe(ctx); return; }
        if (ctx.DutyFailureObserved || ctx.AttemptAborted || ctx.StatusIsError)
        {
            string cause = ctx.StatusIsError && !string.IsNullOrWhiteSpace(ctx.StatusLine) ? ctx.StatusLine
                : ctx.AttemptAborted && !string.IsNullOrWhiteSpace(ctx.AttemptAbortReason) ? ctx.AttemptAbortReason
                : ctx.DutyFailureObserved ? "副本已失败" : "状态异常";
            Hold($"本次副本已结束或中止，请手动处理结算与存档。原因：{cause}", true);
            return;
        }
        var facts = CurrentDutyResumeScenario.ReadFacts(ctx.Duty, false);
        long now = Environment.TickCount64;
        if (facts.Transitioning || !facts.ObservationValid)
        { observation.Expired(false, now); StopRescueMovement(); Hold("等待切层"); return; }
        if (facts.Character != 0 && facts.Character != plan.ExternalSaveCharacter ||
            facts.Job != 0 && facts.Job != plan.ExternalSaveJob)
        { Hold("角色或职业变更。", true); return; }
        bool missing = facts.Character == 0 || facts.Job == 0 ||
            entered && (ctx.Duty.IsInDuty ? facts.DungeonId == 0 || facts.Floor == 0 : !ctx.DutyCompletionObserved);
        bool timeout = observation.Expired(missing, now);
        if (missing)
        {
            StopRescueMovement();
            ctx.Navigator.CancelAll();
            Hold(timeout ? "角色或副本数据持续缺失，已停止协作并保留存档。" : "等待角色与楼层数据恢复", timeout);
            return;
        }
        if (!entered)
        {
            if (!seats.SequenceEqual(PartyRoster.Read())) { ctx.Navigator.CancelAll(); Hold("等待小队数据"); return; }
            if (ctx.Duty.IsInDuty && (!facts.FloorClassified || !facts.InDuty)) { Hold("等待入场数据"); return; }
            if (!Enter(ctx, framework)) return;
            if (!facts.FloorClassified || !facts.InDuty) { Hold("等待入场数据"); return; }
            if (!task.Attach && facts.Floor != group) { Hold("入场楼层与申请不一致。", true); return; }
            if (!ContinueExplorationPolicy.TryAttach(facts, out int observed, out var reason) ||
                observed != group || facts.DungeonId != plan.DungeonId)
            { Hold(reason.Length > 0 ? reason : "实际地宫或层组不符。", true); return; }
            task.Waiting = false;
            entered = true;
        }
        if (!ctx.Duty.IsInDuty && ctx.DutyCompletionObserved) { Finish(ctx); return; }
        if (facts.DungeonId != plan.DungeonId || facts.Floor < group || facts.Floor > group + 9)
        { Hold("副本、角色或职业已变更，已停止协作。", true); return; }
        if (!facts.FloorClassified) { Hold("等待楼层数据"); return; }
        if (Floor != facts.Floor)
        {
            floorLoadedAt = Environment.TickCount64;
            ResetCooperation(facts.Floor);
            Floor = facts.Floor;
        }
        if (!ctx.DutyCompletionObserved && ctx.Duty.IsBossFloor && ctx.Duty.PassageOpen &&
            !Service.DutyState.IsDutyStarted && !Service.Condition[ConditionFlag.InCombat])
            ctx.MarkDutyCompleted();
        if (Returning && exit != null) { Finish(ctx); return; }
        bool rosterAvailable = ObserveRoster(out bool casualty);
        if (Returning)
        {
            // Completion and rewards are authoritative. A missing HP sample
            // cannot veto exit or mark a remote player dead.
            clearedAt ??= now;
            if (Pause.Hold(Floor, true))
            { StopRescueMovement(); Hold("本层手动，等待恢复后退本"); return; }
            if (ctx.TerminalStayRequested && facts.PlayerAlive)
            {
                StopRescueMovement();
                Hold("等待终局奖励与出口核对");
                return;
            }
            if (PartyReturnPolicy.CanExit(ctx.DutyCompletionObserved, ctx.TerminalRewardsRequired, ctx.TerminalStayRequested,
                facts.PlayerAlive, rosterAvailable && casualty, now - clearedAt.Value))
            { Finish(ctx); return; }
            if (!facts.PlayerAlive)
            {
                StopRescueMovement();
                AcceptRaise();
                Hold("通关，等待复活后退本");
                return;
            }
        }
        if (!rosterAvailable)
        {
            StopRescueMovement();
            if (unavailableSince == 0) unavailableSince = Environment.TickCount64;
            bool loading = Environment.TickCount64 - floorLoadedAt < 90000 && seats.SequenceEqual(PartyRoster.Read());
            Hold(loading ? "等待队员加载角色数据" : "队伍数据缺失或成员变更，请重新识别。",
                !loading && Environment.TickCount64 - unavailableSince > 5000);
            return;
        }
        unavailableSince = 0;
        Rescuing = casualty;
        if (DigBoard != null) ObserveDigRoster();
        if (Pause.Hold(Floor, true)) { StopRescueMovement(); Hold("本层手动，下一层自动恢复"); return; }
        if (!facts.PlayerAlive)
        {
            StopRescueMovement();
            AcceptRaise();
            Hold("等待复活或团灭结算");
            return;
        }
        if (WaitForArrival()) { Hold("等待参与队员进入同一楼层"); return; }
        if (UpdateRescue(ctx, casualty)) return;
        ctx.EntryReadyForDuty = true;
        State = ctx.StatusLine = $"第 {Floor} 层 · " + (FocusFollower ? "协助集火" :
            policy.Focus(Floor) ? "集火带队" : "独立选怪");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (ReferenceEquals(Current, this)) Current = null;
        StopRescueMovement();
        entry?.Dispose();
        exit?.Dispose();
        _saveDelete = _fullCleanup = _preDelete = null;
        _cycleGrip?.Dispose();
        _cycleGrip = null;
        context = null;
    }
}
