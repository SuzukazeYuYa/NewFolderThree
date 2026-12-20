using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private static readonly int[] PilgrimsDebugStartFloors = [1, 21, 31, 51, 71];
    private string? _debugStartNotice;

    private void DrawPilgrimsDebugStarts()
    {
        ImGui.Text("朝圣交错路测试起点");
        ImGui.TextWrapped("从指定楼层建立新存档并挑战至 100 层。请在入口 NPC 附近使用，并准备空的存档槽位。");
        bool startDisabled = _ddHost?.FsdActive == true || DeepDungeonHelper.IsInDeepDungeon();
        ImGui.BeginDisabled(startDisabled);
        foreach (var floor in PilgrimsDebugStartFloors)
        {
            if (floor != 1) ImGui.SameLine();
            if (ImGui.Button($"从第 {floor} 层开始##pt_debug_start_{floor}"))
            {
                // Keep normal challenge runs starting at one; these buttons use
                // the existing run-only diagnostic checkpoint route.
                var request = new FsdFarmingRequest(FarmingMode.DeepProgression, SaveUse.Create,
                    1, 1, false, new FarmingTargets(false, true, true, false),
                    new FsdStartRequest(StopAfterFloor: 100, DiagnosticStartFloor: floor,
                        Scenario: FsdStartScenario.Farming));
                ConfirmPilgrimsJob(request.DungeonId, () =>
                {
                    _debugStartNotice = TryStartFarming(request, out var error)
                        ? $"已启动死灵术士模式，从第 {floor} 层挑战至 100 层。"
                        : $"启动失败：{error}";
                }, DebugJobPopup, ref _pendingDebugJob);
            }
        }
        ImGui.EndDisabled();
        DrawPilgrimsJobConfirmation(DebugJobPopup, ref _pendingDebugJob, startDisabled);
        if (_debugStartNotice != null) ImGui.TextWrapped(_debugStartNotice);
        ImGui.Separator();
    }
}
