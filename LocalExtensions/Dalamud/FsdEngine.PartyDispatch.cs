using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using global::Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed partial class PartyDispatch(PartyOrder order, int self, int leader, int? localSlot = null)
{
    internal required Func<string, bool> Send;
    internal readonly PartyOrder Order = order;
    internal readonly PartyBarrier Barrier = new(order.Policy.Participants);
    internal readonly int Self = self;
    internal readonly int Leader = leader;
    internal bool Captain => Self == Leader;
    internal int Group = order.First;
    internal bool Waiting = true, Completed, Cancelled, Released, Wiped;
    internal int? Slot = order.Mode == 0 ? null : localSlot;
    internal PreparedSaveBinding? EntrySource(int maxFloor) => Prepared
        ? new(expectedFloor: Group, requiredSlot: Slot, maxFloor: maxFloor) { PartyEntry = true }
        : null;
    internal int Serial, Attempts;
    internal bool RepeatState;
    internal long NextSend, NextOffer;
    internal int Offers, Polls;
    internal long NextPoll;
    internal long ReleaseAfter, StartedAt;
    internal string Go => $"{PartyOrder.Prefix} {Order.Id} GO {Group}";
    internal bool Paused => (Barrier.Paused & 1 << Self) != 0;
    internal bool Attach => ReattachedGroup == Group || Group == Order.First && Order.Mode == 2;
    internal bool Regrouping => Waiting && Group != Order.First;
    internal bool LocalCycleDeleteDone;
    internal int PreDeletedMask, DeletedMask;
    internal long CycleCompletedAt, RestartAt;
    internal bool RestartPrepared;
    internal bool FinalGroup => Group + 9 >= Order.Last;
    internal void ResetReadiness(long now)
    {
        Barrier.BeginRound(Group, Captain && Regrouping);
        Polls = Attempts = 0;
        NextPoll = now + (Regrouping ? 4000 : 26000);
        NextSend = now + 500 + 430 * Self;
        ReleaseAfter = now + 1500;
        if (Captain) StatePacket(Paused);
    }

    internal bool TryConfirmReturns(long now)
    {
        if (!Captain || !Regrouping || !Barrier.CollectingReturns || !Barrier.AllReported(Group)) return false;
        if (now < ReleaseAfter || ConfirmFailures >= 3) return true;
        if (!Send($"{PartyOrder.Prefix} {Order.Id} CHECK {Group}"))
        {
            ReleaseAfter = now + (++ConfirmFailures == 1 ? 2500 : 9000);
            return true;
        }
        ReleaseAfter = now + 2500;
        Barrier.ConfirmReturns(Leader);
        Polls = 0;
        NextPoll = now + 8000;
        return true;
    }

    internal bool ObserveState(int sender, int seq, int ready, bool paused) =>
        (!Regrouping || ready == Group) && Barrier.Observe(sender, seq, ready, paused);

    internal bool Prepared => Group != Order.First || Order.Mode == 1;
    internal string StatePacket(bool pause)
    {
        int ready = Waiting ? Group : 0;
        Barrier.Observe(Self, ++Serial, ready, pause);
        return $"{PartyOrder.Prefix} {Order.Id} {Serial} {ready} {(pause ? 1 : 0)}";
    }
}

internal partial class FsdEngine
{
    private PartyDispatch? dispatch;
    private readonly Queue<(string Name, uint World, string Text)> inbox = new();
    private bool subscribed, respond = true, useExisting, partyDig = true;
    private bool partyDeleteSave, partyInfinite, partyAutoCleanFull, partyForceDelete;
    private int partyCycles = 1, partyDeleteSlot = 1;
    private int partyCompletedCycles;
    private PartyHeightMode partyHeightMode = PartyHeightMode.Automatic;
    private float partyHeightFixed = -7f;
    private int first = 1, last = 10;
    private int? nextPartySlot;
    private static readonly string[] PartySlots = ["自动按起始层", "存档 1", "存档 2"];
    private static readonly string[] PartyHeightModes = ["自动", "固定", "关闭"];
    private long lastOrder, invalidSince, warnedClockOrder;
    private static long PartyNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string PartyDungeonName(uint dungeon) => dungeon switch
    {
        1 => "死宫",
        2 => "天宫",
        3 => "正统优雷卡",
        _ => "朝圣交错路"
    };

    private void DrawPassageAssistSettings()
    {
        bool changed = false;
        bool moveInCombat = _configuration.Farming.PassageMoveInCombat;
        if (ImGui.Checkbox("传送装置亮起后，战斗中直接前往传送点（边走边打）##passageMoveInCombat", ref moveInCombat))
        {
            _configuration.Farming.PassageMoveInCombat = moveInCombat;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("传送装置亮起且手头工作（挖宝、开箱等）完成后：\n即使仍在战斗中也会导航去传送装置，边走边打；到达后未打完会继续战斗。");

        bool assist = _configuration.Farming.PassageAssistEngaged;
        if (ImGui.Checkbox("在传送点等待时，辅助攻击攻击队友的怪物##passageAssistEngaged", ref assist))
        {
            _configuration.Farming.PassageAssistEngaged = assist;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在传送装置坐标等待换层时：\n若攻击范围内有怪物正在攻击其他玩家，会自动辅助攻击它。");

        if (changed) _configuration.Save();
        ImGui.TextWrapped("本机设置：队长与队员各自独立生效，可在任务进行中随时修改。");
    }

    private void DrawDispatch()
    {
        if (dispatch is not { } task)
        {
            PartySection("本机设置");
            ImGui.Checkbox("允许自动响应队长（本次加载）", ref respond);
            if (respond && !partyListening)
                ImGui.TextDisabled("队员等待队长开始，自动同步高度与挖宝");
            int slotIndex = (nextPartySlot ?? -1) + 1;
            PartyInputWidth();
            if (ImGui.Combo("本机续打槽位", ref slotIndex, PartySlots, PartySlots.Length))
                nextPartySlot = slotIndex == 0 ? null : slotIndex - 1;
            if (nextPartySlot.HasValue)
                ImGui.TextDisabled("仅下次任务有效。新建仍只使用空槽。");
            ImGui.Spacing();
            bool localSaveChanged = false;
            localSaveChanged |= ImGui.Checkbox("存档已满时自动清理##partyLocal", ref partyAutoCleanFull);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("本机设置：各成员按自己的配置清理。新建存档时若两槽皆有存档，清理所选槽位后继续。");
            ImGui.SameLine();
            ImGui.BeginDisabled(!partyAutoCleanFull);
            int localSlot = partyDeleteSlot is 0 ? 0 : 1;
            ImGui.SetNextItemWidth(100);
            if (ImGui.Combo("##partyFullSaveDeletionSlot", ref localSlot, FullSaveDeletionSlotLabels, 2))
            {
                partyDeleteSlot = localSlot;
                localSaveChanged = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("自动删档时若无法确定本场进本使用的槽位（副本内接续/记录丢失），也按此槽位删除。");
            ImGui.EndDisabled();
            ImGui.BeginDisabled(!partyAutoCleanFull);
            localSaveChanged |= ImGui.Checkbox("进入副本前或退出副本后强制删除所选存档槽##partyLocal", ref partyForceDelete);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("本机设置，需先开启「存档已满时自动清理」：\n新建存档入场前、以及退出副本后，若所选槽位有存档，会强制删除。");
            if (partyForceDelete && partyAutoCleanFull)
                ImGui.TextColored(new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f), "有一定丢档风险");
            if (localSaveChanged)
            {
                _configuration.Farming.PartyAutoDeleteSaveWhenFull = partyAutoCleanFull;
                _configuration.Farming.PartyFullSaveDeletionSlot = partyDeleteSlot;
                _configuration.Farming.PartyForceDeleteSlotOnEntry = partyForceDelete;
                _configuration.Save();
            }
            ImGui.Spacing();
            var gripSettings = _configuration.Farming.GripExchange;
            bool partyGrip = gripSettings?.EnabledForParty == true;
            if (ImGui.Checkbox("出本后兑换聚魔柄##partyGrip", ref partyGrip))
            {
                _configuration.Farming.GripExchange ??= new();
                _configuration.Farming.GripExchange.EnabledForParty = partyGrip;
                _configuration.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("本机设置：每轮完成目标层并删档后，如需要则自动前往 NPC 兑换聚魔柄；兑换完成后才向队长发送 ready。");
            if (partyGrip)
            {
                var gripOptions = _configuration.Farming.GripExchange?.ToOptions() ?? new GripExchangeOptions();
                int gripThreshold = gripOptions.Threshold, gripBatch = gripOptions.BatchCount;
                ImGui.SetNextItemWidth(80);
                if (ImGui.InputInt("兑换门槛##partyGripThreshold", ref gripThreshold))
                {
                    _configuration.Farming.GripExchange ??= new();
                    _configuration.Farming.GripExchange.Threshold = AetherpoolExchangePolicy.NormalizeThreshold(gripThreshold);
                    _configuration.Save();
                }
                ImGui.SetNextItemWidth(80);
                if (ImGui.InputInt("兑换数量上限##partyGripBatch", ref gripBatch))
                {
                    _configuration.Farming.GripExchange ??= new();
                    _configuration.Farming.GripExchange.BatchCount = AetherpoolExchangePolicy.NormalizeCount(gripBatch);
                    _configuration.Save();
                }
                ImGui.TextWrapped("武器和防具都达到门槛才兑换；每批会保留再次入场所需的强化。");
            }
            uint gripDungeon = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive).DungeonId;
            if (gripDungeon is < 1 or > 4) gripDungeon = _configuration.Farming.DungeonId;
            if (_aetherpoolTracker.TryGet(gripDungeon, out var gripState))
                ImGui.TextWrapped($"聚魔强化：武器 +{gripState.Weapon?.ToString() ?? "?"}／防具 +{gripState.Armor?.ToString() ?? "?"}（{gripState.Source}）");
            else ImGui.TextWrapped("聚魔强化：尚无本角色的有效读数。");
            ImGui.Spacing();
            if (recoverable != null)
            {
                if (!respond || Environment.TickCount64 > recoverable.RetryUntil) recoverable = null;
                else
                {
                    ImGui.TextWrapped("等待原队长重新确认，两分钟内最多重试两次。本内请队长点「重送状态」。");
                    if (ImGui.Button("取消接续")) recoverable = null;
                }
            }
            return;
        }
        PartySection("当前进度");
        ImGui.TextUnformatted($"第 {task.Group}–{task.Group + 9} 层   /   目标 {task.Order.Last} 层");
        int floorNow = PartyScenario.Current?.Floor ?? 0;
        if (floorNow > 0)
            ImGui.ProgressBar(Math.Clamp((float)(floorNow - task.Order.First + 1) /
                (task.Order.Last - task.Order.First + 1), 0, 1), new System.Numerics.Vector2(-1, 0), $"当前第 {floorNow} 层");
        if (task.Slot is int slot) ImGui.TextUnformatted($"本机组队存档 {slot + 1}");
        ImGui.TextWrapped($"队长同步的飞天遁地：{task.Order.Height.Label}");
        ImGui.TextWrapped(task.Order.Dig
            ? "组队挖宝 · " + (PartyScenario.Current?.DigStatus ?? "等待普通层")
            : "组队挖宝 · 关闭");
        if (observedPartyHeight is { } h && h.Order == task.Order.Id)
            ImGui.TextWrapped($"本机偏移：{h.Actual:+0.0;-0.0;0.0} 米" +
                (h.Planned == h.Actual ? "" : $"（预期 {h.Planned:+0.0;-0.0;0.0} 米，未生效）"));
        if (task.Completed)
        {
            ImGui.TextWrapped(partyNote.Length > 0 ? partyNote : "本组已通关，等待返回入口与重新核对小队。");
            return;
        }
        if (task.Regrouping)
            ImGui.TextWrapped(task.Barrier.ConfirmingReturns ? "全员已报到，正在复核本组就绪与暂停状态。" :
                "已回入口，等待同队成员出本并重新报到。本内外队频互不可见。");
        else if (task.Waiting) ImGui.TextWrapped("等待参与者就绪及所有暂停发起人继续。");
        PartySection("小队状态");
        if (ImGui.BeginTable("##PartyStatus", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("成员", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            for (int i = 0; i < partySeats.Length; i++)
            {
                if ((partySettings.Participants & 1 << i) == 0) continue;
                string status = task.Failures[i] ?? ((task.Barrier.Paused & 1 << i) != 0 ? "申请暂停" :
                    task.Regrouping && !task.Captain && i == task.Leader ? "等待队长在本外放行" :
                    task.Regrouping && task.Captain && !task.Barrier.Ready(i, task.Group) ?
                        task.Barrier.ConfirmingReturns ? "等待再次确认" : "等待出本报到" :
                    task.Waiting && !task.Captain && i == task.Leader ? "队长 · 等待放行" :
                    task.Waiting ? task.Barrier.Ready(i, task.Group) ? "已就绪" : $"等待第 {task.Group} 层就绪回复" :
                    task.Attach ? "接续中" : PartyScenario.Current is { } active &&
                        (active.Arrival.Missing & 1 << i) == 0 ? "已入场" : "等待入场");
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(partySeats[i].Name);
                ImGui.TableSetColumnIndex(1);
                if (task.Failures[i] != null || (task.Barrier.Paused & (1 << i)) != 0)
                    ImGui.TextColored(new System.Numerics.Vector4(1, .72f, .32f, 1), status);
                else ImGui.TextWrapped(status);
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        if (PartyButton(!task.Paused ? "暂停" : task.Waiting ? "继续" : "取消暂停"))
        {
            PublishState(task, !task.Paused);
            task.RepeatState = true;
            task.Attempts = 1;
            task.NextSend = Environment.TickCount64 + 3500;
        }
        ImGui.SameLine();
        if (PartyButton("重送状态") && task.AllowResend(Environment.TickCount64))
        {
            if (PartyScenario.Current is { Floor: > 0 } scenario)
            {
                if (task.Captain && !scenario.Returning)
                    task.Send($"{PartyOrder.Prefix} {task.Order.Id} RESUME {task.Group} {scenario.Floor}");
                scenario.ResyncFloor();
            }
            else if (task.Captain && task.Released) task.Send(task.Go);
            else if (task.Captain)
            {
                if (task.Group == task.Order.First) task.Send(task.Order.Encode(partyKey));
                task.RestartPolling(Environment.TickCount64);
            }
            else PublishState(task, task.Paused);
        }
        if (task.Captain && task.Waiting && (task.Exhausted || task.ConfirmFailures >= 3 || task.GoAttempts >= 3))
            ImGui.TextWrapped("已达询问上限。请核对队员自动响应、版本与双方系统时间。校时后请重新开始。");
        else if (task.Waiting && Environment.TickCount64 - task.StartedAt > 30000 && task.Barrier.Paused == 0)
            ImGui.TextWrapped("等待超过 30 秒。请核对队员自动响应、版本、队频及双方系统时间。");
        if (partyNote.Length > 0) ImGui.TextWrapped(partyNote);
    }

    private void DrawPartyStart()
    {
        PartySection("开始任务");
        bool captain = PartySelf >= 0 && partySeats[PartySelf].Leader;
        if (!captain) { ImGui.TextWrapped("调度者须与游戏小队队长一致，请由小队队长开始。"); return; }
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        uint dungeon = facts.InDuty ? facts.DungeonId : _configuration.Farming.DungeonId;
        ImGui.Checkbox("组队挖宝", ref partyDig);
        if (partyDig && ImGui.IsItemHovered())
            ImGui.SetTooltip("各自分房盲踩，发现者开箱，全队完成或确认领取后下楼。");
        int heightIndex = (int)partyHeightMode;
        PartyInputWidth();
        if (ImGui.Combo("飞天遁地", ref heightIndex, PartyHeightModes, PartyHeightModes.Length))
            partyHeightMode = (PartyHeightMode)heightIndex;
        if (partyHeightMode == PartyHeightMode.Fixed)
        {
            PartyInputWidth();
            ImGui.SliderFloat("普通层偏移（米）", ref partyHeightFixed, -15, 15, "%.1f");
        }
        bool partySettingsChanged = false;
        partySettingsChanged |= ImGui.Checkbox("达到目标后自动删除存档", ref partyDeleteSave);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("每轮完成目标层数的全部十层组后，删除各成员进本时使用的存档槽；若还有下一轮，删档完成后队长自动重新开始。");
        if (partyDeleteSave)
        {
            ImGui.SameLine();
            partySettingsChanged |= ImGui.Checkbox("无限循环", ref partyInfinite);
            if (!partyInfinite)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("循环");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(70);
                partySettingsChanged |= ImGui.InputInt("##partyCycles", ref partyCycles);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("次");
            }
        }
        if (partySettingsChanged)
        {
            partyCycles = Math.Clamp(partyCycles, 1, 999);
            _configuration.Farming.PartyCycles = partyCycles;
            _configuration.Farming.PartyInfinite = partyInfinite;
            _configuration.Farming.PartyDeleteSave = partyDeleteSave;
            _configuration.Save();
        }
        if (partyDeleteSave)
            ImGui.TextWrapped(partyInfinite
                ? "已开启自动删档：完成后删档并无限循环，直到手动停止。"
                : $"已开启自动删档：完成 {Math.Max(1, partyCycles)} 轮后删档并停止；未完成前仍保留当前存档。");
        PartySection($"入场设置 · {PartyDungeonName(dungeon)}");
        if (facts.InDuty)
        {
            if (facts.Floor > last) last = (facts.Floor + 9) / 10 * 10;
            ImGui.TextDisabled($"从当前第 {facts.Floor} 层接续");
        }
        else
        {
            ImGui.Checkbox("使用既有存档", ref useExisting);
            if (useExisting) ImGui.TextWrapped("填写存档显示的起始层。若两档同层，请各自在上方指定本机槽位。");
            PartyInputWidth();
            ImGui.InputInt("起始层", ref first, 10);
        }
        PartyInputWidth();
        ImGui.InputInt("目标层（10 的倍数）", ref last, 10);
        ImGui.Spacing();
        bool start = PartyButton("开始组队任务");
        ImGui.SameLine();
        ImGui.BeginDisabled(Environment.TickCount64 < partyShareAfter);
        bool share = PartyButton("分享分工");
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("只发送分工。开始任务时才会同步高度与组队挖宝。");
        if (share) { SharePartyAssignment(); return; }
        if (!start || !PartyStillMatches()) return;
        int floor = first;
        if (facts.InDuty && !ContinueExplorationPolicy.TryAttach(facts, out floor, out partyNote)) return;
        var height = new PartyHeight(partyHeightMode, partyHeightMode == PartyHeightMode.Fixed
            ? (int)MathF.Round(partyHeightFixed * 10) : 0);
        int cycles = partyDeleteSave ? Math.Clamp(partyCycles, 1, 999) : 1;
        bool infinite = partyDeleteSave && partyInfinite;
        var order = new PartyOrder(PartyNow, dungeon, floor, last, facts.InDuty ? 2 : useExisting ? 1 : 0,
            partySettings, height, partyDig, infinite ? 1 : cycles, infinite, partyDeleteSave);
        if (!PartyOrder.Read(order.Encode(partyKey), partyKey, partySeats.Length, PartyNow, out _) ||
            (partySettings.Participants & 1 << PartySelf) == 0)
        { partyNote = "请核对参与名单、起始层（1、11…）与目标层。"; return; }
        StartOrder(order);
    }

    private void StartOrder(PartyOrder order, bool automatic = false)
    {
        int leader = Array.FindIndex(partySeats, x => x.Leader);
        if (leader < 0 || PartySelf < 0 || (order.Policy.Participants & 1 << leader) == 0 ||
            (order.Policy.Participants & 1 << PartySelf) == 0 || IsRunActive || ProgressionPauseLocked) return;
        if (!automatic) partyCompletedCycles = 0;
        partySettings = order.Policy;
        partyProposal = null;
        invalidSince = 0;
        recoverable = null;
        dispatch = new(order, PartySelf, leader, nextPartySlot) { Send = SendPartyPacket };
        nextPartySlot = null;
        BeginRound(dispatch);
        if (dispatch != null) lastOrder = order.Id;
    }

    private void BeginRound(PartyDispatch task)
    {
        bool resume = task.ReattachedGroup == task.Group;
        task.Completed = false;
        task.Waiting = !resume;
        task.Released = resume;
        task.LocalCycleDeleteDone = false;
        task.PreDeletedMask = task.DeletedMask = 0;
        task.CycleCompletedAt = task.RestartAt = 0;
        task.RestartPrepared = false;
        task.BeginHandshake();
        StartPartyRound(task);
        if (dispatch == null)
        {
            if (task.Captain && task.Group != task.Order.First)
                task.Send($"{PartyOrder.Prefix} {task.Order.Id} STOP");
            else if (!task.Captain)
                ReportPartyFailure(task, task.StartFailure, true);
        }
    }

    private void StartPartyRound(PartyDispatch task)
    {
        var o = task.Order;
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        string error = "";
        task.RoundJob = facts.Job;
        if (!task.Attach && (Service.Condition[ConditionFlag.BoundByDuty] ||
            Service.Condition[ConditionFlag.BoundByDuty56] || Service.Condition[ConditionFlag.BoundByDuty95] ||
            !PtEntryText.TryForDungeon(o.Dungeon, out var text) ||
            !task.Prepared && !text.SupportsStartFloor(task.Group)))
        { partyNote = "请确认已离开其他副本，并选择有效的新建楼层或既有存档。"; dispatch = null; return; }
        if (facts.Transitioning || !facts.PlayerAlive || facts.Character != partySeats[task.Self].Id ||
            facts.Job == 0 || facts.InDuty != task.Attach ||
            task.Attach && (!ContinueExplorationPolicy.TryAttach(facts, out int group, out error) ||
                group != task.Group || facts.DungeonId != o.Dungeon) ||
            o.Dungeon is 1 or 2 && facts.Job is not (23 or 31 or 38) ||
            !FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
                true, true, false, out var template, out error, o.Dungeon))
        { partyNote = error.Length > 0 ? error : "请核对职业、角色存活、地宫与楼层。"; dispatch = null; return; }
        var p = o.Policy;
        var plan = o.BindRoundPlan(template!, task.Group, facts.Character, facts.Job);
        task.StartedAt = Environment.TickCount64;
        partyNote = "";
        task.StartFailure = "START";
        if (!TryStartOutsideDutyFsd(() => new PartyScenario(plan, task.Group, partySeats, task.Self, p,
            s => partyNote = s, task, _aetherpoolTracker), 1, false, DetailedMapUsagePolicy.ScenarioKey(plan), out error)
            || PartyScenario.Current == null)
        {
            dispatch = null;
            if (partyNote.Length == 0) partyNote = error;
            return;
        }
        task.RepeatState = false;
        task.ResetReadiness(Environment.TickCount64);
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-round-wait", new { task.Group, task.Captain, task.Self,
            entryMode = task.Attach ? "attach" : task.Prepared ? "existing" : "new",
            sourceSlot = task.Slot, plan.StartFloor, o.Last, paused = task.Barrier.Paused, participants = task.Order.Policy.Participants });
    }

    private void PublishState(PartyDispatch task, bool paused)
    {
        var text = task.StatePacket(paused);
        if (!task.Captain && !task.Send(text))
            partyNote = "队频发送失败，请重送状态。";
    }

    private bool SendPartyPacket(string data)
    {
        bool sent = DispatchCompanionCommand("/p " + data);
        RecordPartyPacket(data, sent ? "sent" : "send-failed", dispatch?.Self ?? -1);
        return sent;
    }

    // Log routing information only. Never write chat, names or roster fingerprints.
    private void RecordPartyPacket(string data, string direction, int seat)
    {
        var fields = data.Split(' ', 9);
        string action = fields.Length switch
        {
            9 when fields[2] == "DIG" => "DIG",
            9 => "ORDER",
            >= 3 when fields[2] is "STOP" or "CHECK" or "GO" or "IN" or "BOSS" or "USE" or "FULL" or "RAISE" or "FAIL" or "RESUME" or "PRE" or "DEL" or "READY" => fields[2],
            5 => "STATE",
            _ => "UNKNOWN"
        };
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-message", new {
            protocol = PartyOrder.Prefix, direction, action, seat, group = dispatch?.Group,
            floor = PartyScenario.Current?.Floor });
    }

    private void ReceiveParty(string name, uint world, string text)
    {
        if (text.Length > 220 || world == 0) return;
        var seats = PartyRoster.Read();
        int sender = Array.FindIndex(seats, s => s.Name == name && s.World == world);
        if (sender < 0)
        {
            int match = Array.FindIndex(seats, s => s.Name == name);
            if (match >= 0 && Array.FindLastIndex(seats, s => s.Name == name) == match) sender = match;
        }
        if (sender < 0 || seats[sender].Id == Service.PlayerState.ContentId) return;
        if (!text.StartsWith(PartyOrder.Prefix + " ", StringComparison.Ordinal))
        {
            partyNote = "检测到旧版组队消息，请全队更新至相同版本后再开始。";
            return;
        }
        if (dispatch is not { } task)
        {
            if (TryRecoverParty(seats, sender, text)) return;
            if (!respond || IsRunActive || !seats[sender].Leader) return;
            long now = PartyNow;
            if (!PartyOrder.Read(text, PartyRoster.Key(seats), seats.Length, now, out var order, out var delta))
            {
                if (delta is long skew && now - skew != warnedClockOrder && now - skew > lastOrder)
                {
                    warnedClockOrder = now - skew;
                    partyNote = $"启动指令与本机时间相差约 {Math.Abs(skew) / 1000} 秒，已停止接收本次指令。请双方在 Windows「设置 → 时间和语言 → 日期和时间」点「立即同步」，再由队长重新开始。";
                    Service.Chat.Print($"[NF3] {partyNote}");
                }
                return;
            }
            if (order.Id <= lastOrder) return;
            int local = Array.FindIndex(seats, s => s.Id == Service.PlayerState.ContentId);
            if (local < 0 || (order.Policy.Participants & 1 << local) == 0) return;
            IdentifyParty();
            if (partySeats.SequenceEqual(seats))
            {
                StartOrder(order);
                if (dispatch != null) RecordPartyPacket(text, "received", sender);
            }
            return;
        }
        if (task.Cancelled || !seats.SequenceEqual(partySeats) || (task.Order.Policy.Participants & 1 << sender) == 0 ||
            !text.StartsWith($"{PartyOrder.Prefix} {task.Order.Id} ", StringComparison.Ordinal)) return;
        RecordPartyPacket(text, "received", sender);
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} CHECK {task.Group}" && sender == task.Leader && task.Waiting)
        {
            // CHECK is a fresh request, including after the initial retries
            // were exhausted on the other side of an instance boundary.
            task.RequestState(Environment.TickCount64);
            return;
        }
        if (text == task.Go && sender == task.Leader && task.Waiting && !task.Paused)
        {
            task.Released = true;
            task.Waiting = false;
            return;
        }
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} STOP" && sender == task.Leader)
        { task.Cancelled = true; return; }
        var fields = text.Split(' ');
        if (fields.Length >= 3 && fields[2] == "FAIL")
        {
            if (task.ReceiveFailure(sender, fields))
                partyNote = $"{seats[sender].Name} · {task.Failures[sender]}";
            return;
        }
        if (fields.Length >= 4 && fields[1] == task.Order.Id.ToString() &&
            int.TryParse(fields[3], out int signalGroup) && signalGroup == task.Group)
        {
            if (fields[2] == "PRE")
            {
                task.PreDeletedMask |= 1 << sender;
                return;
            }
            if (fields[2] is "DEL" or "READY")
            {
                task.DeletedMask |= 1 << sender;
                return;
            }
        }
        if (fields.Length >= 4 && fields[1] == task.Order.Id.ToString() &&
            fields[2] is "IN" or "BOSS" or "FULL" or "USE" or "RAISE" or "DIG")
        {
            PartyScenario.Current?.ReceiveSignal(sender, fields);
            return;
        }
        if (fields.Length != 5 || fields[1] != task.Order.Id.ToString() ||
            !int.TryParse(fields[2], out int seq) || !int.TryParse(fields[3], out int ready) ||
            fields[4] is not ("0" or "1")) return;
        if (!task.ObserveState(sender, seq, ready, fields[4] == "1")) return;
        if (task.Failures[sender] != null) { task.Failures[sender] = null; partyNote = ""; }
        if (task.Captain && task.Released && ready == task.Group && fields[4] == "0" &&
            Environment.TickCount64 >= task.ReleaseAfter)
        {
            task.Send(task.Go);
            task.ReleaseAfter = Environment.TickCount64 + 2500;
        }
    }

    private bool HandleCycleCompleted(PartyDispatch t, long now)
    {
        if (!t.Captain) return false;
        int participants = t.Order.Policy.Participants;
        int mask = t.DeletedMask | (t.LocalCycleDeleteDone ? 1 << t.Self : 0);
        for (int i = 0; i < 4; i++)
            if ((participants & 1 << i) != 0 && t.Failures[i] != null)
            {
                partyNote = $"{partySeats[i].Name} · {t.Failures[i]}，自动循环已停止。";
                t.Cancelled = true;
                return false;
            }
        if ((mask & participants) != participants)
        {
            if (t.CycleCompletedAt == 0) t.CycleCompletedAt = now;
            if (now - t.CycleCompletedAt >= 180000)
            {
                partyNote = "等待队员完成删档/聚魔柄兑换并准备完毕超时，任务已停止。";
                t.Cancelled = true;
                return false;
            }
            partyNote = $"已完成本轮，等待队员完成删档/兑换并准备完毕 ({System.Numerics.BitOperations.PopCount((uint)(mask & participants))}/{System.Numerics.BitOperations.PopCount((uint)participants)})";
            return true;
        }
        if (!t.RestartPrepared)
        {
            t.RestartPrepared = true;
            partyCompletedCycles++;
            t.RestartAt = now + 1500;
            return true;
        }
        if (now < t.RestartAt) return true;
        bool more = t.Order.Infinite || partyCompletedCycles < t.Order.Cycles;
        if (!more)
        {
            partyNote = "已完成全部循环并删除存档。";
            return false;
        }
        var seats = PartyRoster.Read();
        if (!seats.SequenceEqual(partySeats) || !partySeats.Any(s => s.Leader && s.Id == Service.PlayerState.ContentId))
        {
            partyNote = "小队或队长已变更，取消自动开始下一轮。";
            return false;
        }
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        if (facts.Transitioning || !facts.ObservationValid || facts.InDuty || !facts.PlayerAlive ||
            DutyState.IsClientTransitioning || IsRunActive || ProgressionPauseLocked ||
            Service.Condition[ConditionFlag.BoundByDuty] || Service.Condition[ConditionFlag.BoundByDuty56] ||
            Service.Condition[ConditionFlag.BoundByDuty95])
        {
            if (now - t.RestartAt > 60000)
            {
                partyNote = "已删除存档，但长时间无法开始下一轮，任务已停止。";
                t.Cancelled = true;
                return false;
            }
            partyNote = "已删除存档，等待返回入口后开始下一轮。";
            return true;
        }
        long id = Math.Max(PartyNow, lastOrder + 1);
        var next = t.Order with { Id = id, Mode = 0 };
        dispatch = null;
        StartOrder(next, automatic: true);
        if (dispatch != null)
        {
            partyNote = $"循环：第 {partyCompletedCycles + 1} 轮已开始。";
            return true;
        }
        partyNote = "自动开始下一轮失败。";
        return false;
    }

    private void TickPartyDispatch()
    {
        if (!subscribed) { Service.Chat.ChatMessage += OnPartyProposal; subscribed = true; }
        while (inbox.TryDequeue(out var item)) ReceiveParty(item.Name, item.World, item.Text);
        if (dispatch is not { } t) return;
        long now = Environment.TickCount64;
        bool checkRoster = !t.Cancelled && !DutyState.IsClientTransitioning && PartyScenario.Current?.Returning != true;
        var roster = checkRoster ? PartyRoster.Read() : partySeats;
        if (!partySeats.SequenceEqual(roster))
        {
            if (invalidSince == 0)
            {
                invalidSince = now;
                if (t.Regrouping) t.ResetReadiness(now);
            }
            if ((t.Regrouping || t.Completed && t.Group + 9 < t.Order.Last) &&
                !PartyRoster.IsAlliance && PartyRoster.PartialDuringReturn(partySeats, roster))
            {
                partyNote = "队员仍在退本或加载小队，名单恢复后重新报到。可手动停止协作。";
                return;
            }
            bool loading = (t.Completed || t.Waiting) && (roster.Length == 0 || !roster.Any(x => x.Leader));
            if (now - invalidSince < (loading ? 90000 : 5000))
            { partyNote = loading ? "等待过图后的小队名单，尚未放行。" : "队伍或队长不一致，暂停调度并等待确认。"; return; }
            partyNote = "小队队长或成员不一致，任务已停止。";
            t.Cancelled = true;
        }
        else
        {
            if (invalidSince != 0)
            {
                partyNote = "";
                if (t.Regrouping && checkRoster)
                {
                    // Stagger from roster recovery, not from the earlier zone-out.
                    t.NextSend = now + 500 + 430 * t.Self;
                    t.NextPoll = now + 4000;
                }
            }
            invalidSince = 0;
        }
        if (t.Cancelled || PartyScenario.Current == null)
        {
            if (!t.Cancelled && t.Completed && t.Group + 9 < t.Order.Last)
            {
                if (DutyState.IsClientTransitioning || IsRunActive || _dutyState?.IsTransitioning == true ||
                    Service.Condition[ConditionFlag.BoundByDuty] || Service.Condition[ConditionFlag.BoundByDuty56] ||
                    Service.Condition[ConditionFlag.BoundByDuty95] || Service.Condition[ConditionFlag.WatchingCutscene] ||
                    Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]) return;
                var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
                if (!facts.ObservationValid || facts.Transitioning || facts.InDuty ||
                    !facts.PlayerAlive || facts.Character == 0 || facts.Job == 0)
                { partyNote = "已返回入口，等待本机角色与副本数据恢复。"; return; }
                t.Group += 10;
                t.Retries = 0;
                BeginRound(t);
                return;
            }
                    if (!t.Cancelled && t.Completed && t.Order.DeleteSave && t.FinalGroup)
                    {
                        if (HandleCycleCompleted(t, now)) return;
                    }
            if ((!t.Completed || t.Cancelled) && !t.Wiped && t.Captain) t.Send($"{PartyOrder.Prefix} {t.Order.Id} STOP");
            if (!t.Captain && !t.Completed && !t.Wiped && !t.Cancelled)
                ReportPartyFailure(t, t.EndFailure ?? "INTERRUPTED", t.EndFailure == null);
            dispatch = null;
            if (PartyScenario.Current != null) _ddHost?.StopFsd("party-cancel");
            return;
        }
        if (DutyState.IsClientTransitioning) return;
        if (!t.Waiting)
        {
            if (!t.Captain && t.Attempts < 3 && now >= t.NextSend && t.RepeatState)
            {
                PublishState(t, t.Paused);
                t.Attempts++;
                t.NextSend = now + 6000;
            }
            return;
        }
        if (t.Captain && t.Group == t.Order.First && t.Offers < 3 && now >= t.NextOffer &&
            (t.Offers == 0 || !t.Barrier.CanStart(t.Group) && t.Barrier.Paused == 0))
        {
            t.Send(t.Order.Encode(partyKey));
            t.Offers++;
            t.NextOffer = now + 9000;
        }
        // A first report proves the member returned, not that everyone
        // heard their latest pause. Ask again once all can share party chat.
        if (t.TryConfirmReturns(now))
        {
            if (t.Barrier.ConfirmingReturns)
                _ddHost?.Context?.RecordDiagnostic?.Invoke("party-return-check", new { t.Group, paused = t.Barrier.Paused });
            return;
        }
        if (t.Captain && t.GoAttempts < 3 && (t.Group != t.Order.First || t.Offers > 0) && now >= t.ReleaseAfter && t.Barrier.CanStart(t.Group))
        {
            t.GoAttempts++;
            t.ReleaseAfter = now + 2500;
            if (t.Send(t.Go)) { t.Waiting = false; t.Released = true; }
            else partyNote = "开始消息发送失败，等待重送。";
        }
        // Once the bounded retries are spent, still accept a late report or a manual resend.
        if (!t.Exhausted && PartyReturnPolicy.NeedsPoll(t.Captain, t.Waiting, t.Paused, t.Barrier.CanStart(t.Group), now, t.NextPoll))
        {
            t.SchedulePoll(now);
            t.Send($"{PartyOrder.Prefix} {t.Order.Id} CHECK {t.Group}");
        }
        if (!t.Captain && now >= t.NextSend && t.Attempts < 3 && (!t.Paused || t.Attempts < 2))
        {
            PublishState(t, t.Paused);
            t.NextSend = now + 8500;
            t.Attempts++;
        }
    }
}
