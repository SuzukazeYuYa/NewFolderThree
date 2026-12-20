using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private void DrawSecondSaveStart(uint dungeon, int end, FarmingPreferences preferences)
    {
        var starts = FreeExplorationPolicy.NewSaveStarts(dungeon).Where(x => x + 9 <= end).ToArray();
        if (starts.Length == 0) return;
        int index = Array.IndexOf(starts, preferences.SecondSaveStart);
        if (index < 0) index = starts.Length - 1;
        ImGui.SetNextItemWidth(180);
        if (ImGui.Combo("另一档为空时的起始楼层##secondStart", ref index,
            starts.Select(x => $"{x} 层").ToArray(), starts.Length))
        {
            preferences.SecondSaveStart = starts[index];
            _configuration.Save();
        }
    }

    /// <summary>
    /// 樓層下拉的寬度：只依可能出現的最長文字計算，能把文字完整顯示就好，不多佔版面。
    /// </summary>
    private static float FloorComboWidth(string[] labels)
    {
        float width = 0f;
        foreach (string label in labels)
            width = MathF.Max(width, ImGui.CalcTextSize(label).X);
        // 下拉箭頭與左右內距約 30 餘像素。
        return width + 32f;
    }

    private void DrawFreeExplorationSelection(bool running)
    {
        var settings = _configuration.Farming;
        var preferences = settings.GetFreeExplorationPreferences();
        DrawExternalSaveSelection(running);
        ImGui.BeginDisabled(running);
        bool inDuty = _currentInDeepDungeon || _dutyState?.IsInDuty == true;
        bool continuation = inDuty || _useExternalSave;
        int start = inDuty && _dutyState is { Floor: > 0 } duty ? (duty.Floor - 1) / 10 * 10 + 1
            : _useExternalSave && _externalSelected is { } selected ? selected.StartFloor : preferences.StartFloor;
        bool changed = false;
        // 兩個樓層下拉共用同一寬度：依最大樓層文字計算，21 層和 100 層看起來一樣寬。
        int max = settings.DungeonId == 1 ? 200 : 100;
        float floorComboWidth = FloorComboWidth([$"{max} 层"]);
        if (continuation)
            ImGui.TextWrapped(inDuty ? "起点沿用目前进度；只需选择结束楼层。"
                : _externalSelected is { } source ? $"起点沿用存档进度：{source.StartFloor} 层。"
                : "请先读取并选择已有存档。");
        else
        {
            int[] starts = FreeExplorationPolicy.NewSaveStarts(settings.DungeonId);
            int index = Math.Max(0, Array.IndexOf(starts, start));
            if (starts.Length > 0 && !starts.Contains(start))
            {
                preferences.StartFloor = start = starts[index];
                changed = true;
            }
            string[] startLabels = starts.Select(x => $"{x} 层").ToArray();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("起始楼层");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(floorComboWidth);
            if (ImGui.Combo("##freeStart", ref index, startLabels, startLabels.Length))
            {
                preferences.StartFloor = start = starts[index];
                changed = true;
            }
        }
        if (start >= 1 && start <= max - 9 && start % 10 == 1)
        {
            int[] ends = Enumerable.Range(0, (max - start + 1) / 10).Select(x => start + 9 + x * 10).ToArray();
            int index = Math.Max(0, Array.IndexOf(ends, preferences.EndFloor));
            if (!ends.Contains(preferences.EndFloor)) { preferences.EndFloor = ends[index]; changed = true; }
            string[] endLabels = ends.Select(x => $"{x} 层").ToArray();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("结束楼层");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(floorComboWidth);
            if (ImGui.Combo("##freeEnd", ref index, endLabels, endLabels.Length))
            {
                preferences.EndFloor = ends[index];
                changed = true;
            }
        }
        if (continuation && preferences.KeepSave && preferences.Cycles == 2)
        {
            if (inDuty || _externalSelected is { } first && _externalSlots.Any(s => s.Index != first.Index && s.Empty))
                DrawSecondSaveStart(settings.DungeonId, preferences.EndFloor, preferences);
            else if (_externalSelected.HasValue)
                ImGui.TextWrapped("另一存档依现有进度续打，达标即结束。");
        }
        else ImGui.TextWrapped("到达结束楼层才计 1 轮。两个空档共用起始楼层，起点须已解锁。");
        ImGui.EndDisabled();
        if (changed) _configuration.Save();
    }

    private bool TryResolveSelectedExternalSave(uint dungeon, out SaveSlotSnapshot selected, out string error)
    {
        selected = _externalSelected.GetValueOrDefault();
        error = "深层迷宫、角色、职业或选档已变更；请重新读取并选择存档。";
        if (_externalSelected == null || _externalDungeon != dungeon ||
            _externalCharacter != Service.PlayerState.ContentId || _externalJob == 0 ||
            _externalJob != Service.LocalPlayer?.ClassJob.RowId) return false;
        return TryReadExternalSaveList(dungeon, out var fresh, out error) &&
            ExternalSavePolicy.TryValidate(selected, fresh, dungeon, out error);
    }

    private FsdControlResult StartFreeExploration(FsdStartRequest request, uint dungeon)
    {
        if (request.StopAfterFloor.HasValue || request.DiagnosticStartFloor.HasValue || request.ResumeSlot.HasValue ||
            request.HoldOnFailure || request.HoldAfterClear || request.Scenario == FsdStartScenario.ControlledSurvey)
            return new(false, "自由探索不能混用诊断起点、停止层或保留现场参数。");
        if (dungeon is 1 or 2 && Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
            return new(false, "死宫／天宫须使用机工士、吟游诗人或舞者。");
        var preferences = _configuration.Farming.GetFreeExplorationPreferences();
        SaveSlotSnapshot selected = default;
        if (_useExternalSave && !TryResolveSelectedExternalSave(dungeon, out selected, out var selectionError))
            return new(false, selectionError);
        if (_useExternalSave)
        {
            if (!TryCreateContinuationPlan(dungeon, selected.StartFloor, _externalCharacter, _externalJob,
                    out var continuedPlan, out var continuedError)) return new(false, continuedError);
            return StartModeContinuation(continuedPlan!, selected);
        }
        int cycles = preferences.KeepSave ? TaskContinuationPolicy.RetainedCycles(preferences.Cycles) : preferences.Cycles;
        bool infinite = !preferences.KeepSave && preferences.Infinite;
        if (!FreeExplorationPolicy.TryCreate(dungeon, preferences.StartFloor,
                preferences.EndFloor, cycles, infinite, new(preferences.BandedEnabled == true,
                    preferences.OpenGold, preferences.OpenSilver, preferences.OpenBronze),
                preferences.AggressiveChestInteraction, false, out var plan, out var error,
                preferences.BlindSearchRangeEnabled, preferences.BlindSearchStartFloor, preferences.BlindSearchEndFloor, preferences.NoBlindSearch))
            return new(false, error);
        plan = TaskContinuationPolicy.WithRetention(plan!, preferences.KeepSave) with
        {
            ContinueOnFailure = preferences.ContinueOnFailure
        };
        var session = new FarmingSession(plan)
        {
            IsPausedSlotProtected = slot => IsPausedSlotProtected(dungeon, slot)
        };
        bool started = TryStartOutsideDutyFsd(() => CreateLocalFarmingScenario(session), cycles, infinite, null, out error);
        if (started) { _farmingError = null; _configuration.Save(); }
        return new(started, error);
    }
}
