using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    // Deliberately session-local. Reloading never selects or starts a saved task.
    private bool _useExternalSave;
    private SaveSlotSnapshot[] _externalSlots = [];
    private SaveSlotSnapshot? _externalSelected;
    private uint _externalDungeon, _externalJob;
    private ulong _externalCharacter;

    private void DrawExternalSaveSelection(bool running)
    {
        if (_currentInDeepDungeon || _dutyState?.IsInDuty == true) return;
        ImGui.BeginDisabled(running);
        bool existing = _useExternalSave;
        if (ImGui.Checkbox("使用已有存档续打", ref existing))
        {
            _useExternalSave = existing;
            _externalSelected = null;
            _externalSlots = [];
            _farmingError = null;
        }
        if (_useExternalSave)
        {
            string dungeonName = _configuration.Farming.DungeonId switch
            {
                1 => "死者宫殿",
                2 => "天之御柱",
                3 => "正统优雷卡",
                _ => "朝圣交错路"
            };
            ImGui.TextWrapped($"请先打开挑战“{dungeonName}”的存档面板，再点击“读取原生存档列表”读取数据并选择槽位。按所选模式续打；保档与重开规则由下方选项决定。");
            if (ImGui.Button("读取原生存档列表"))
            {
                _externalSelected = null;
                _externalSlots = [];
                uint dungeon = _configuration.Farming.DungeonId;
                if (TryReadExternalSaveList(dungeon, out var slots, out var error))
                {
                    _externalSlots = slots.ToArray();
                    _externalDungeon = dungeon;
                    _externalCharacter = Service.PlayerState.ContentId;
                    _externalJob = Service.LocalPlayer?.ClassJob.RowId ?? 0;
                    _farmingError = null;
                }
                else _farmingError = error;
            }
            foreach (var slot in _externalSlots)
            {
                bool usable = !slot.Empty && slot.Enterable && slot.Index is 0 or 1;
                ImGui.BeginDisabled(!usable);
                bool selected = _externalSelected == slot;
                if (ImGui.RadioButton($"存档 {slot.Index + 1}：{(slot.Empty ? "空檔" : slot.Progress)} — {(slot.Enterable ? "原生允許入場" : "原生禁止入場／已完成或失敗")}##existing{slot.Index}", selected))
                    _externalSelected = slot;
                ImGui.EndDisabled();
            }
            ImGui.TextWrapped("出现原生风险提示时，请阅读并手动决定；插件不自动确认未知对话。");
        }
        ImGui.EndDisabled();
    }

    private bool TryReadExternalSaveList(uint dungeon, out IReadOnlyList<SaveSlotSnapshot> slots, out string error)
    {
        slots = [];
        error = "请在副本外、加载完成后，打开对应深层迷宫的原生读档列表。";
        if (_currentInDeepDungeon || _dutyState?.IsInDuty == true || DutyState.IsClientTransitioning ||
            Service.LocalPlayer is not { IsDead: false } || Service.PlayerState.ContentId == 0) return false;
        try
        {
            if (!PtEntryText.TryForDungeon(dungeon, out var text)) return false;
            var ui = EntryUiReader.Read(text, 1);
            if (ui.Kind != EntryUiKind.ReadSaves || ui.Slots is not { Count: 2 } read) return false;
            slots = read;
            error = string.Empty;
            return true;
        }
        catch (Exception failure)
        {
            error = "无法可靠读取原生存档列表；未进行入场操作：" + failure.Message;
            Service.Log.Warning(failure, "[FSD.ExternalSave] Read failed");
            return false;
        }
    }

    private FsdControlResult StartExternalSave(FsdStartRequest request, uint dungeon)
    {
        if (request.StopAfterFloor.HasValue || request.DiagnosticStartFloor.HasValue || request.ResumeSlot.HasValue ||
            request.HoldOnFailure || request.HoldAfterClear)
            return new(false, "正式已有档续打不能混用诊断或副本内接管参数。");
        if (_externalSelected is not { } selected || _externalDungeon != dungeon ||
            _externalCharacter != Service.PlayerState.ContentId ||
            _externalJob == 0 || _externalJob != Service.LocalPlayer?.ClassJob.RowId)
            return new(false, "深层迷宫、角色、职业或选档已变更；请重新读取并选择存档。");
        if (dungeon is 1 or 2 && _externalJob is not (23 or 31 or 38))
            return new(false, "死宫／天宫须使用机工士、吟游诗人或舞者。");
        if (!TryReadExternalSaveList(dungeon, out var fresh, out var error) ||
            !ExternalSavePolicy.TryValidate(selected, fresh, dungeon, out error)) return new(false, error);
        if (!TryCreateContinuationPlan(dungeon, selected.StartFloor, _externalCharacter, _externalJob,
                out var plan, out error)) return new(false, error);
        return StartModeContinuation(plan!, selected);
    }

    private void ValidateExternalSaveCharacter()
    {
        if (!IsRunActive || _ddHost?.Context?.FarmingPlan is not { ExternalSave: true } plan ||
            DutyState.IsClientTransitioning || Service.LocalPlayer == null) return;
        if (!ExternalSavePolicy.MatchesCharacter(plan, Service.PlayerState.ContentId,
                Service.LocalPlayer.ClassJob.RowId))
        {
            _farmingError = "已有档续打的角色或职业已变更；停止并保留存档。";
            _ddHost.StopFsd("external-save-identity-changed");
        }
    }
}
