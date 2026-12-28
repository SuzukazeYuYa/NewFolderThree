using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public void DrawPartyPanel()
    {
        ThrowIfDisposed();
        _module.DrawPartyPanel();
    }
}

internal partial class FsdEngine
{
    private PartySeat[] partySeats = [];
    private string partyKey = "", partyNote = "";
    private PartyPolicy partySettings;
    private PartyPolicy? partyProposal;
    private long partyShareAfter;
    private bool partyListening;
    private int PartySelf => Array.FindIndex(partySeats, s => s.Id == Service.PlayerState.ContentId);

    private void ForgetParty()
    {
        recoverable = null;
        partyListening = false;
        partyProposal = null;
        partySeats = [];
        partyKey = "";
    }

    private void IdentifyParty()
    {
        ForgetParty();
        partySeats = PartyRoster.Read();
        partyKey = PartyRoster.Key(partySeats);
        int leader = Array.FindIndex(partySeats, s => s.Leader);
        if (partyKey.Length == 0 || leader < 0 || PartySelf < 0)
        {
            ForgetParty();
            partyNote = "请先组成 2–4 人小队，等待队员数据完整再识别。";
            return;
        }
        partySettings = new((1 << partySeats.Length) - 1, leader, 1 << leader, 1 << leader, 61, 3, true);
        partyListening = true;
        partyNote = "已识别。手动队友请取消参与分工。";
    }

    private void OnPartyProposal(IHandleableChatMessage message)
    {
        if (message.LogKind != XivChatType.Party) return;
        if (message.Message.TextValue.StartsWith(PartyOrder.Prefix + " ", StringComparison.Ordinal) ||
            message.Message.TextValue.StartsWith("NF3P", StringComparison.Ordinal) ||
            message.Message.TextValue.StartsWith("NFT-P", StringComparison.Ordinal))
        {
            var player = message.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
            if (player != null && inbox.Count < 32)
                inbox.Enqueue((player.PlayerName, player.World.RowId, message.Message.TextValue.Trim()));
            return;
        }
        if (!partyListening || IsRunActive) return;
        var text = message.Message.TextValue.Trim();
        if (!PartyPolicy.TryRead(text, partyKey, partySeats.Length, out var proposal)) return;
        var sender = message.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        if (sender != null && !partySeats.Any(s => s.Leader && s.Name == sender.PlayerName)) return;
        if (PartySelf >= 0 && !partySeats[PartySelf].Leader)
            partyProposal = proposal;
    }

    private bool PartyStillMatches()
    {
        if (PartySelf >= 0 && partyKey.Length != 0 && partySeats.SequenceEqual(PartyRoster.Read())) return true;
        ForgetParty();
        partyNote = "小队队长或成员不一致，请重新识别。";
        return false;
    }

    private static int PartyBit(string label, int mask, int bit)
    {
        bool value = (mask & bit) != 0;
        return ImGui.Checkbox(label, ref value) ? value ? mask | bit : mask & ~bit : mask;
    }

    private bool _partyBodyOpen;

    private void PartySection(string title)
    {
        ClosePartySection();
        FsdSection.Header(title);
        FsdSection.BeginBody();
        _partyBodyOpen = true;
    }

    private void ClosePartySection()
    {
        if (!_partyBodyOpen) return;
        FsdSection.EndBody();
        _partyBodyOpen = false;
    }

    private static bool PartyButton(string label) =>
        ImGui.Button(label, new System.Numerics.Vector2(
            Math.Min(ImGui.GetFontSize() * 7, ImGui.GetContentRegionAvail().X), 0));

    private static void PartyInputWidth() =>
        ImGui.SetNextItemWidth(Math.Min(260, ImGui.GetContentRegionAvail().X * .57f));

    private void DrawPartyAssignments()
    {
        PartySection("队员分工");
        var p = partySettings;
        int members = p.Participants, caller = p.Caller, strength = p.Strength, steel = p.Steel;
        if (ImGui.BeginTable("##PartyAssignments", 5, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            try
            {
                ImGui.TableSetupColumn("成员", ImGuiTableColumnFlags.WidthStretch, 1);
                float width = ImGui.GetFontSize() * 2.5f;
                ImGui.TableSetupColumn("参与", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("带队", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("自身", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("防御", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableHeadersRow();
                for (int i = 0; i < partySeats.Length; i++)
                {
                    ImGui.PushID(i);
                    int bit = 1 << i;
                    var seat = partySeats[i];
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted(seat.Name + (i == PartySelf ? " · 我" : "") + (seat.Leader ? " · 队长" : ""));
                    ImGui.TableSetColumnIndex(1);
                    ImGui.BeginDisabled(i == caller);
                    members = PartyBit("##参与", members, bit);
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(2);
                    ImGui.BeginDisabled((members & bit) == 0);
                    if (ImGui.RadioButton("##带队", caller == i)) caller = i;
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(3);
                    ImGui.BeginDisabled((members & bit) == 0);
                    strength = PartyBit("##强化自身", strength, bit);
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(4);
                    ImGui.BeginDisabled((members & bit) == 0);
                    steel = PartyBit("##强化防御", steel, bit);
                    ImGui.EndDisabled();
                    ImGui.PopID();
                }
            }
            finally { ImGui.EndTable(); }
        }
        PartySection("战斗与探索");
        int focus = p.FocusFrom;
        PartyInputWidth();
        ImGui.InputInt("集火起始层", ref focus);
        ImGui.TextDisabled("0 不集火，1 全程集火，其他数值从指定层开始");
        bool split = p.Divide;
        ImGui.Checkbox("分房搜普通箱", ref split);
        ImGui.SameLine();
        int boxes = PartyBit("金", p.Chests, 1);
        ImGui.SameLine();
        boxes = PartyBit("银", boxes, 2);
        ImGui.SameLine();
        boxes = PartyBit("铜", boxes, 4);
        partySettings = new(members, caller, members & strength, members & steel, Math.Clamp(focus, 0, 200), boxes, split);
    }

    private void SharePartyAssignment()
    {
        if (!PartyStillMatches()) return;
        partyShareAfter = Environment.TickCount64 + 5000;
        partyNote = DispatchCompanionCommand("/p " + partySettings.Encode(partyKey))
            ? "已提交队频设置。" : "发送失败，请手动对齐设置。";
    }

    internal void DrawPartyPanel()
    {
        ImGui.PushID("NF3Party");
        _partyBodyOpen = false;
        try
        {
            ImGui.TextWrapped("组队协作（测试）· 2–4 人，建议 4 名远程 DPS。尚未适配正攻（非飞天遁地）。");
            if (ImGui.CollapsingHeader("操作指引##PartyHelp"))
            {
                ImGui.TextWrapped("全队更新至同版插件，确认输出循环，到同一入口。内置循环支持四宫机工士、正统优雷卡与朝圣交错路黑魔法师。");
                ImGui.TextWrapped("队员开启自动响应。队长在 FSD 选好地宫，设置分工、起始层和目标层后开始。自身、防御栏指定强化道具使用者。");
                ImGui.TextWrapped("分享分工不启动任务。开始时统一应用队长的挖宝和高度设置，任务结束后恢复。");
                ImGui.TextWrapped("续打填存档起始层。两档同层时，开始前各自指定槽位。暂停在出本后生效，由发起人解除。");
                ImGui.TextWrapped("开启自动删档后，完成目标层会删除本轮进本使用的存档，队长自动开始下一轮。中途掉线丢失进度时，重新勾选「使用既有存档」并填写当前起始层即可继续。");
            }
            DrawDispatch();
            PartySection("传送协作（本机设置）");
            DrawPassageAssistSettings();
            if (PartyScenario.Current is { } active)
            {
                PartySection("当前状态");
                ImGui.TextWrapped(active.State);
                ImGui.TextWrapped("本层手动只影响自己，下一层自动恢复。");
                if (PartyButton("本层手动")) active.Pause.Pause(active.Floor);
                ImGui.SameLine();
                if (PartyButton("立即恢复")) active.Pause.Resume();
                ImGui.SameLine();
                if (ImGui.Button("停止协作"))
                {
                    if (dispatch != null) dispatch.EndFailure = "MANUAL";
                    _ddHost?.StopFsd("party-manual");
                }
                return;
            }
            if (dispatch is { } pending)
            {
                if (ImGui.Button("停止协作")) pending.Cancelled = true;
                return;
            }
            if (IsRunActive || ProgressionPauseLocked) { ImGui.TextWrapped("请先结束当前任务。"); return; }
            if (!partyListening && PartyRoster.Read() is { Length: >= 2 and <= 4 } roster &&
                roster.Any(s => s.Leader && s.Id == Service.PlayerState.ContentId))
                IdentifyParty();
            if (PartyButton("识别小队")) IdentifyParty();
            if (partyListening)
            {
                ImGui.SameLine();
                if (PartyButton("清除识别")) { ForgetParty(); partyNote = ""; }
            }
            if (partyListening)
            {
                if (partyProposal is { } proposed)
                {
                    if (ImGui.Button("载入队频设置（不启动）") && PartyStillMatches())
                    { partySettings = proposed; partyProposal = null; partyNote = "请核对下方设置，再启动。"; }
                    if (!partyListening) return;
                }
                DrawPartyAssignments();
                DrawPartyStart();
            }
            if (partyNote.Length != 0) ImGui.TextWrapped(partyNote);
        }
        catch (Exception ex)
        {
            ImGui.TextWrapped($"组队面板错误：{ex.Message}");
        }
        finally
        {
            ClosePartySection();
            ImGui.PopID();
        }
    }
}
