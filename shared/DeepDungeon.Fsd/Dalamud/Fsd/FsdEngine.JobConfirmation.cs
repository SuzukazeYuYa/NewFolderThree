using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private const string FarmingJobPopup = "职业建议###fsd_farming_job";
    private const string ResumeJobPopup = "职业建议###fsd_resume_job";
    private const string DebugJobPopup = "职业建议###fsd_debug_job";
    private JobConfirmation? _pendingFarmingJob, _pendingResumeJob, _pendingDebugJob;

    private sealed record JobConfirmation(uint DungeonId, ulong Character, uint Job, string Message, Action Continue);

    private static void ConfirmPilgrimsJob(uint dungeonId, Action start, string popup, ref JobConfirmation? pending)
    {
        // 職業建議彈窗已停用：目前職業不在推薦名單內也直接開始。
        // 需要恢復時，註解掉下面的 start(); 並取消這段註解即可。
        // ulong character = Service.PlayerState.ContentId;
        // uint job = Service.LocalPlayer?.ClassJob.RowId ?? 0;
        // if (!RecommendedJobPolicy.TryGetWarning(dungeonId, job, out string message))
        // {
        //     start();
        //     return;
        // }
        //
        // pending = new JobConfirmation(dungeonId, character, job, message, start);
        // ImGui.OpenPopup(popup);
        start();
    }

    private static void DrawPilgrimsJobConfirmation(string popup, ref JobConfirmation? pending, bool startDisabled)
    {
        if (!ImGui.IsPopupOpen(popup))
        {
            pending = null;
            return;
        }
        if (!ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize)) return;

        Action? start = null;
        try
        {
            if (pending is not { } request || request.Character != Service.PlayerState.ContentId ||
                request.Job != (Service.LocalPlayer?.ClassJob.RowId ?? 0))
            {
                pending = null;
                ImGui.CloseCurrentPopup();
                return;
            }

            ImGui.TextUnformatted(request.Message);
            ImGui.TextUnformatted("目前职业不在推荐名单内，是否继续？");
            ImGui.Spacing();
            bool cancel = ImGui.Button("取消");
            ImGui.SameLine();
            ImGui.BeginDisabled(startDisabled || request.Job == 0 || request.Character == 0);
            bool confirm = ImGui.Button("确定");
            ImGui.EndDisabled();
            if (cancel || confirm)
            {
                if (confirm) start = request.Continue;
                pending = null;
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }

        start?.Invoke();
    }
}
