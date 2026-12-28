using FFXIVClientStructs.FFXIV.Client.Enums;
using System.Diagnostics;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum EntryOutcome { Pending, Entered, SourceVerified, Conflict, SourceConflict, SaveSlotsFull }
internal readonly record struct EntryResult(EntryOutcome Outcome, int Slot, int Floor, string Reason);

/// <summary>One goal, observed UI content, one guarded command. No remembered UI steps.</summary>
internal sealed class DungeonEntryController : IDisposable
{
    // 組隊隊長重試入場的最小間隔：同一個申請太久沒有結果就重送。
    private const int LeaderRetryMilliseconds = 3000;
    private readonly DungeonData _dungeon;
    private readonly int _requestedFloor, _preferredSlot;
    private readonly PreparedSaveBinding? _prepared;
    private readonly bool _verifyOnly, _strictSlot;
    private readonly int? _replacementSlot;
    private EntranceWindowCleanup _cleanup = new();
    private EntryDispatchGate _dispatch = new(InteractionTiming.GetTransitionRetryMilliseconds());
    private RunContext? _context;
    private PtEntryText? _text;
    private NavigationHelper? _navigation;
    private SaveSlotSnapshot? _bound;
    private bool _verifiedSource;
    private long _nextReadAt;
    private long _lastNativeRequestAt = long.MinValue;
    private long _panelsAbsentSince;
    private string _lastStatus = "";
    internal bool InspectOnly { get; init; }
    public bool IsPrepared => _context != null;
    public EntryResult Result { get; private set; } = new(EntryOutcome.Pending, -1, 0, "");
    public int SourceFloor => _bound is { Empty: false } source ? source.StartFloor : _requestedFloor;
    public int SourceSlot => _bound?.Index ?? -1;
    public SaveSlotSnapshot? ReplacementCandidate { get; private set; }

    public DungeonEntryController(DungeonData dungeon, int floor, int preferredSlot = 0,
        PreparedSaveBinding? prepared = null, bool verifyOnly = false, int? replacementSlot = null,
        bool strictSlot = false)
    {
        if ((prepared?.InspectSlot != null || prepared?.FailedAttemptFloor != null) && !verifyOnly)
            throw new ArgumentException("只读验证绑定只能用于验证模式。", nameof(prepared));
        _dungeon = dungeon;
        _requestedFloor = floor;
        _preferredSlot = preferredSlot;
        _prepared = prepared;
        _verifyOnly = verifyOnly;
        _replacementSlot = replacementSlot;
        _strictSlot = strictSlot;
    }

    private readonly PartyEntryGuard partyEntry = new();

    public void Prepare(RunContext context)
    {
        _context = context;
        if (!_verifyOnly) context.EntryReadyForDuty = false;
        _navigation = new(context.Navigator);
        try
        {
            _text = PtEntryText.ForDungeon(_dungeon.DutyDungeonId);
            if (_prepared == null) _ = _text.FloorLabel(_requestedFloor);
            _cleanup = new();
            _dispatch = new(InteractionTiming.GetTransitionRetryMilliseconds());
            _panelsAbsentSince = 0;
            SetStatus("等待可识别的入口 UI。");
        }
        catch (Exception ex) { Fail($"无法初始化入场控制器：{ex.Message}"); }
    }

    public unsafe EntryResult Update()
    {
        var ctx = _context;
        if (ctx == null || _text == null || Result.Outcome != EntryOutcome.Pending) return Result;
        if (DutyState.IsClientTransitioning || ctx.Duty.IsTransitioning)
        { _navigation?.Cancel(); SetStatus("等待过图与角色加载。"); return Result; }
        long now = Environment.TickCount64;
        if (now < _nextReadAt) return Result;
        _nextReadAt = now + 100;

        if (!ctx.Duty.IsInDuty)
        {
            if (!_cleanup.Ready(ctx)) return Result;
        }

        var ui = EntryUiReader.Read(_text, SourceFloor);
        bool manualParty = PartyScenario.Current == null;
        int partyMembers = manualParty ? PartyEntryRole.Members : 1;
        bool selfIsLeader = manualParty && PartyEntryRole.SelfIsLeader;
        bool startsDuty = !manualParty || PartyEntryWaitPolicy.StartsDuty(partyMembers, selfIsLeader);
        if (_dispatch.Pending is { Action: nameof(EntryAction.Commence) } &&
            (ctx.Duty.IsInDuty || !ui.QueuePending &&
                (ui.Kind is EntryUiKind.EntranceMenu or EntryUiKind.ReadSaves ||
                 ui.Kind == EntryUiKind.None && ui.QueueState == ContentsFinderQueueState.None &&
                 _dispatch.ResultStillUnconfirmed(now))))
            _dispatch.ClearReceipt();
        // 多人組隊時隊長不因為隊員還沒準備好而停下來：隊員不能立刻參加時，遊戲只會把
        // 申請打回去或回一個無法辨識的否決對話，這裡清掉本次憑證、關掉否決對話，照原本
        // 步驟（確認存檔、清理存檔、再送出申請）一直重試。
        bool leaderInParty = manualParty && PartyEntryWaitPolicy.RetriesRejectedCommence(partyMembers, selfIsLeader, ctx.Duty.IsInDuty);
        // 組隊入場時存檔來源的暫時變更也不判死，一律回到選槽步驟重試。
        bool retriesSourceConflict = manualParty && partyMembers > 1 && !_verifyOnly && !InspectOnly;
        if (leaderInParty && _dispatch.Pending != null && _dispatch.SinceDispatch(now) >= LeaderRetryMilliseconds)
        {
            if (ui.Kind == EntryUiKind.Unknown && ui.Addon is "SelectYesno" or "Talk" or "EventTalk")
                DeepDungeonUi.TryCloseAddon(ui.Addon);
            RetryLeaderEntry($"{_dispatch.Pending?.Action} unconfirmed, ui={ui.Kind}/{ui.Addon}");
        }
        bool waitingForEntry = _dispatch.Pending is { Action: nameof(EntryAction.Commence) };
        if (waitingForEntry && ui.Kind == EntryUiKind.None && !ui.QueuePending)
        {
            SetStatus(PartyWaitingText("已送出入场确认，等待可识别的任务状态或过图。", partyMembers, selfIsLeader));
            return Result;
        }
        // Loading and unrelated modals do not acknowledge a sent operation.
        if (ui.ConfirmDisabled)
            _dispatch.ObserveDisabledControl(ui.Revision);
        else if (ui.Kind is not (EntryUiKind.Incomplete or EntryUiKind.Unknown))
            _dispatch.Observe(ui.Revision, now, preservePending: waitingForEntry);
        if (ui.Kind != EntryUiKind.None) _navigation?.Cancel();
        if (!ctx.Duty.IsInDuty && ui.QueuePending && ui.QueueMatches)
            DeepDungeonUi.CloseSaveAndMenuIfNoModal();
        if (PartyScenario.Current != null && !ctx.Duty.IsInDuty)
        {
            if (partyEntry.Expired(now, ui.QueuePending && ui.QueueMatches))
                return Fail("组队入场申请长时间无响应，已停止并保留存档。");
            if (partyEntry.Blocks(ui.Kind))
            {
                _navigation?.Cancel();
                SetStatus("组队入场已提交，等待下一步确认或过图。");
                return Result;
            }
        }
        if (_verifyOnly)
        {
            if (ctx.Duty.IsInDuty) return Fail("存档验证期间不应入场。");
            if (_verifiedSource)
            {
                if (ui.Kind is EntryUiKind.ReadSaves or EntryUiKind.EntranceMenu)
                { DeepDungeonUi.TryCloseAddon(ui.Addon); return Result; }
                if (ui.Kind == EntryUiKind.None)
                { Result = new(EntryOutcome.SourceVerified, SourceSlot, SourceFloor, "已验证来源存档。"); return Result; }
            }
        }

        var facts = new EntryFacts(false, ctx.Duty.IsInDuty, ctx.Duty.DungeonId, ctx.Duty.Floor,
            ui.Kind, _bound.HasValue, ui.QueuePending, ui.QueueMatches, partyMembers <= 1, startsDuty);
        var decision = EntryUiPolicy.Decide(facts, _dungeon.DutyDungeonId, SourceFloor, _prepared == null);
        if (InspectOnly)
        {
            if (decision.Action == EntryAction.SelectSave)
            {
                if (ui.Slots == null || !_dispatch.IsStable(now)) return Result;
                var slots = ui.Slots.Select(slot => new { slot = slot.Index + 1, empty = slot.Empty,
                    floor = slot.StartFloor, enterable = slot.Enterable, progress = slot.Progress }).ToArray();
                Service.Log.Information("[FSD.Command] operation=saves data={Result:l}",
                    System.Text.Json.JsonSerializer.Serialize(new { ok = true, dungeon = _dungeon.DutyDungeonId, slots }));
                return Result = new(EntryOutcome.SourceVerified, -1, 0, "已读取存档。");
            }
            if (decision.Action is not (EntryAction.InteractNpc or EntryAction.OpenSaves or EntryAction.Wait))
                return Fail("查询存档时遇到其他入场操作，已停止。");
        }
        if (decision.Action == EntryAction.Conflict)
        {
            // 隊長在組隊入場前遇到衝突（例如存檔對話型態與預期不同）時不停下，重試。
            if (leaderInParty)
            {
                RetryLeaderEntry(decision.Reason);
                return Result;
            }
            return Fail(decision.Reason);
        }
        if (decision.Action == EntryAction.Complete)
        {
            if (!DeepDungeonUi.WaitAndCloseSaveAndMenuAfterEntry(ref _panelsAbsentSince))
            {
                SetStatus("已入场，正在关闭残留入口窗口。");
                return Result;
            }
            Result = new(EntryOutcome.Entered, SourceSlot, SourceFloor, decision.Reason);
            ctx.EntryReadyForDuty = true;
            SetStatus(decision.Reason);
            return Result;
        }
        if (decision.Action == EntryAction.Wait)
        {
            // 隊長在組隊入場前只會卡在載入中或遊戲的否決對話上，統一顯示等待隊員準備。
            SetStatus(leaderInParty && ui.Kind is EntryUiKind.Unknown or EntryUiKind.Incomplete
                ? PartyEntryWaitPolicy.LeaderWaitingStatus
                : decision.Reason + (ui.Detail.Length > 0 ? $" [{ui.Addon}: {ui.Detail}]" : ""));
            return Result;
        }
        if (waitingForEntry && decision.Action != EntryAction.Commence)
        {
            SetStatus(PartyWaitingText("已送出入场确认，等待原任务的结果。", partyMembers, selfIsLeader));
            return Result;
        }

        // Between server-driven dialogs the parent list can briefly be exposed.
        // Do not submit a second slot request before the next modal arrives.
        if (decision.Action is EntryAction.OpenSaves or EntryAction.SelectSave &&
            _lastNativeRequestAt != long.MinValue && now - _lastNativeRequestAt < 500)
            return Result;

        if (decision.Action == EntryAction.SelectSave)
        {
            if (ui.Slots == null || !_dispatch.IsStable(now)) return Result;
            if (_prepared != null)
            {
                if (!BindPrepared(ui.Slots, out string error))
                {
                    if (retriesSourceConflict)
                    {
                        RetrySourceConflict(error, partyMembers, selfIsLeader);
                        return Result;
                    }
                    return Fail(error, sourceConflict: true);
                }
                if (_verifyOnly) { _verifiedSource = true; return Result; }
            }
            else if (_bound == null)
            {
                var candidates = ui.Slots.Where(slot => slot.Empty && slot.Enterable && (!_strictSlot || slot.Index == _preferredSlot)).ToArray();
                if (candidates.Length == 0)
                {
                    const string full = "存档列表没有可用空槽，无法新建。";
                    if (_replacementSlot is not { } slot || SaveSlotReplacementPolicy.FindCandidate(ui.Slots, slot) is not { } candidate)
                        return Fail(full);
                    ReplacementCandidate = candidate;
                    SetStatus("两个存档槽皆已使用。");
                    Result = new(EntryOutcome.SaveSlotsFull, -1, SourceFloor, full);
                    return Result;
                }
                _bound = candidates.FirstOrDefault(slot => slot.Index == _preferredSlot, candidates[0]);
            }
            if (!ui.Slots.Any(slot => SameSource(_bound!.Value, slot) && slot.Enterable &&
                (_prepared?.RequireCheckpointMatch != true || slot == _bound.Value)))
            {
                const string changed = "绑定的来源存档已变更，无法确认入场来源。";
                if (retriesSourceConflict || (manualParty && PartyEntryRole.Members > 1 && PartyEntryRole.SelfIsLeader))
                {
                    RetrySourceConflict(changed, partyMembers, selfIsLeader);
                    return Result;
                }
                return Fail(changed, sourceConflict: true);
            }
        }
        if (decision.Action == EntryAction.InteractNpc)
        {
            if (_lastNativeRequestAt != long.MinValue && now - _lastNativeRequestAt < InteractionTiming.GetTransitionRetryMilliseconds()) return Result;
            ApproachNpc(now);
            return Result;
        }
        bool canRetry = decision.Action switch
        {
            EntryAction.SelectSave or EntryAction.SelectFixedParty or EntryAction.AdvanceExplanation or
                EntryAction.SelectFloor or EntryAction.Confirm =>
                !ui.ConfirmDisabled && !ui.QueuePending && ui.QueueState == ContentsFinderQueueState.None,
            EntryAction.Commence => !ui.ConfirmDisabled && ui.QueueState == ContentsFinderQueueState.Ready,
            _ => false,
        };
        if (!_dispatch.CanDispatch(now, canRetry))
        {
            if (_dispatch.Pending is { } pending)
                SetStatus(PartyWaitingText(_dispatch.ResultStillUnconfirmed(now) ? $"已送出 {pending.Action}，尚未观测到{pending.Expected}，目前画面未提供可重送的证据。"
                    : $"已送出 {pending.Action}，等待{pending.Expected}。", partyMembers, selfIsLeader));
            return Result;
        }

        // Re-resolve the live addon and exact content in the same framework callback.
        var current = EntryUiReader.Read(_text, SourceFloor);
        if (current.Kind != ui.Kind || current.Revision != ui.Revision ||
            current.ConfirmDisabled || current.QueueState != ui.QueueState ||
            current.QueuePending != ui.QueuePending || current.QueueMatches != ui.QueueMatches)
            return Result;
        bool sent = decision.Action switch
        {
            EntryAction.OpenSaves => EntryUiReader.ActivateChoice((AtkUnitBase*)current.Address, _text["START_MENU_ENTER"]),
            EntryAction.SelectSave => _bound is { } slot && DeepDungeonUi.ClickSaveSlotForEntry(slot.Index),
            EntryAction.SelectFixedParty => EntryUiReader.ActivateSelectStringChoice((AtkUnitBase*)current.Address, _text["ENTER_MENU_FIXED"]),
            EntryAction.SelectFloor => EntryUiReader.ActivateSelectStringChoice((AtkUnitBase*)current.Address, _text.FloorLabel(SourceFloor)),
            EntryAction.Confirm => DeepDungeonUi.Fire((AtkUnitBase*)current.Address, 0),
            EntryAction.AdvanceExplanation => DeepDungeonUi.Fire((AtkUnitBase*)current.Address),
            EntryAction.Commence => DeepDungeonUi.ClickCommenceButton(),
            _ => false
        };
        string confirmation = decision.Action switch
        {
            EntryAction.OpenSaves => "读取存档列表",
            EntryAction.SelectSave => "入场对话或任务申请",
            EntryAction.Commence => "任务入场结果",
            _ => "下一个入场画面或任务申请"
        };
        // Opening the read-only list is safe on a still-matching entrance menu.
        _dispatch.RecordDispatch(now, sent && decision.Action != EntryAction.OpenSaves
            ? new(decision.Action.ToString(), confirmation) : null);
        if (sent)
        {
            _lastNativeRequestAt = now;
            if (PartyScenario.Current != null) partyEntry.Sent(decision.Action, now);
            if (decision.Action is EntryAction.Commence or EntryAction.Confirm)
            {
                ctx.PreEntryUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                try { ctx.PreEntryServerTime = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime(); }
                catch { ctx.PreEntryServerTime = 0; }
                ctx.EntrySaveSlot = SourceSlot;
            }
        }
        SetStatus(sent ? decision.Reason : "原生操作未送出；等待重试。");
        ctx.RecordDiagnostic?.Invoke("entry-action", new { action = decision.Action.ToString(), ui.Kind,
            ui.Addon, ui.AddonId, sourceSlot = SourceSlot, floor = SourceFloor, sent });
        Service.Log.Info($"[DungeonEntry] action={decision.Action}, ui={ui.Kind}, slot={SourceSlot}, floor={SourceFloor}, sent={sent}");
        return Result;
    }

    private bool BindPrepared(IReadOnlyList<SaveSlotSnapshot> slots, out string error)
    {
        if (!_prepared!.Observe(slots, out var source, out error)) return false;
        _bound = source;
        if (_context != null) _context.PreparedSaveDescription = _prepared.Description;
        return true;
    }

    private static bool SameSource(in SaveSlotSnapshot expected, in SaveSlotSnapshot actual) =>
        expected.Index == actual.Index && expected.Empty == actual.Empty && expected.StartFloor == actual.StartFloor &&
        expected.Progress == actual.Progress && expected.Identity == actual.Identity;

    private void ApproachNpc(long now)
    {
        var npc = NpcInteractionGuard.FindByBaseId(_dungeon.NpcDataId);
        var player = Service.LocalPlayer;
        if (InspectOnly && (npc == null || player == null ||
            !NpcInteractionGuard.InteractionRange.HasArrived(player.Position, npc.Position)))
        { Fail("已离开入口 NPC 的互动范围。"); return; }
        if (npc == null || player == null) { SetStatus("等待入口 NPC 与角色。"); return; }
        if (!NpcInteractionGuard.InteractionRange.HasArrived(player.Position, npc.Position))
        {
            if (!Gameplay.Dalamud.World.VNav.NavmeshReady()) { SetStatus("等待入口导航网格。"); return; }
            var state = _navigation!.Navigate(npc.Position, player.Position, NpcInteractionGuard.InteractionRange);
            SetStatus($"前往入口 NPC：{state}");
            return;
        }
        _navigation?.Cancel();
        if (!_dispatch.CanDispatch(now))
        {
            if (_dispatch.Pending is { } pending) SetStatus($"已与入口 NPC 互动，等待{pending.Expected}。");
            return;
        }
        if (NpcInteractionGuard.TryInteract(_dungeon.NpcDataId, _dungeon.Name, out var status, requireFacing: true))
        {
            // Turning alone must not start the interaction retry timer.
            _dispatch.RecordDispatch(now);
            _lastNativeRequestAt = now;
        }
        SetStatus(status);
    }

    // 組隊入場：存檔來源變更（例如隊友的行為讓存檔列表刷新）時不判死，放下舊的綁定
    // 與這次的憑證，回到選槽步驟重新綁定並重試。
    private void RetrySourceConflict(string note, int partyMembers, bool selfIsLeader)
    {
        _bound = null;
        _dispatch.ClearReceipt();
        _lastNativeRequestAt = long.MinValue;
        SetStatus(PartyWaitingText("存档来源已变更；重试入场。", partyMembers, selfIsLeader));
        Service.Log.Info($"[DungeonEntry] party source retry: {note}");
    }

    // 多位組隊的隊長重試：清掉這次沒被確認的憑證與節流時間，下一輪照原本的入場步驟重做，
    // 不把「隊員還沒準備好」判成錯誤停下來。
    private void RetryLeaderEntry(string note)
    {
        _dispatch.ClearReceipt();
        _lastNativeRequestAt = long.MinValue;
        SetStatus(PartyEntryWaitPolicy.LeaderWaitingStatus);
        Service.Log.Info($"[DungeonEntry] party-leader retry: {note}");
    }

    // 多人入場的等待文案要說清楚在等誰：隊長等隊員準備，隊員等隊長參加任務。單人沿用原本文案。
    private static string PartyWaitingText(string fallback, int partyMembers, bool selfIsLeader) =>
        partyMembers > 1 ? PartyEntryWaitPolicy.WaitingStatus(partyMembers, selfIsLeader) : fallback;

    private EntryResult Fail(string reason, bool sourceConflict = false)
    {
        Result = new(sourceConflict ? EntryOutcome.SourceConflict : EntryOutcome.Conflict, SourceSlot, SourceFloor, reason);
        if (_context != null) _context.StatusIsError = true;
        SetStatus(reason);
        _navigation?.Cancel();
        return Result;
    }
    
    private void SetStatus(string status)
    {
        if (_context != null) _context.StatusLine = status;
        if (_lastStatus == status) return;
        _lastStatus = status;
        Service.Log.Info($"[DungeonEntry] {status}");
    }
    public void Dispose() { _navigation?.Cancel(); _context = null; }
}
