using System.Numerics;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    private static readonly Vector4 BlacklistWarnColor = new(1f, 0.75f, 0.35f, 1f);
    private static readonly Vector4 BlacklistOkColor = new(0.6f, 0.6f, 0.6f, 1f);

    private string _blacklistDraft = string.Empty;

    public void DrawAutoAttackBlacklistSettings()
    {
        var farming = _settings.Farming;

        bool enabled = farming.AutoAttackBlacklistEnabled;
        if (ImGui.Checkbox("啟用怪物黑名單##blacklistEnabled", ref enabled))
        {
            farming.AutoAttackBlacklistEnabled = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("名單內的怪沒有仇恨時不選中、不攻擊、也不挑釁拉怪；\n被牠或隊友的戰鬥帶進仇恨後照常還手。首領樓層不受影響。");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var names = farming.AutoAttackBlacklist ??= new List<string>();

        ImGui.SetNextItemWidth(280);
        ImGui.InputTextWithHint("##blacklistDraft", "輸入怪物名稱後按新增", ref _blacklistDraft, 200);
        bool deactivated = ImGui.IsItemDeactivatedAfterEdit();
        bool enterPressed = ImGui.IsKeyPressed(ImGuiKey.Enter) && deactivated;
        ImGui.SameLine();
        bool canAdd = !string.IsNullOrWhiteSpace(_blacklistDraft);
        ImGui.BeginDisabled(!canAdd);
        if (ImGui.Button("新增") || canAdd && enterPressed)
        {
            string name = _blacklistDraft.Trim();
            if (!names.Exists(existing => string.Equals(existing?.Trim(), name, StringComparison.OrdinalIgnoreCase)))
                names.Add(name);
            _blacklistDraft = string.Empty;
            _settings.Save();
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(names.Count == 0);
        if (ImGui.Button("清空全部"))
        {
            names.Clear();
            _settings.Save();
        }
        ImGui.EndDisabled();

        ImGui.Spacing();
        if (names.Count == 0)
            ImGui.TextDisabled("名單為空；沒有條目時不會過濾任何怪。");

        int removeAt = -1;
        for (int i = 0; i < names.Count; i++)
        {
            ImGui.PushID(i);

            string name = names[i] ?? string.Empty;
            ImGui.SetNextItemWidth(280);
            if (ImGui.InputText("##blacklistName", ref name, 200))
                names[i] = name;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

            ImGui.SameLine();
            if (ImGui.Button("刪除")) removeAt = i;

            ImGui.PopID();
        }

        if (removeAt >= 0)
        {
            names.RemoveAt(removeAt);
            _settings.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var (resolved, total) = AutoAttackBlacklistNames.Coverage(names);
        bool allResolved = total > 0 && resolved >= total;
        if (total == 0)
        {
            ImGui.TextColored(BlacklistOkColor, "尚未新增任何名稱");
        }
        else
        {
            ImGui.TextColored(allResolved ? BlacklistOkColor : BlacklistWarnColor,
                allResolved
                    ? $"已匹配全部 {total} 條名稱"
                    : $"已匹配 {resolved} / {total} 條，其餘名稱在本機資料表找不到（需與遊戲內名稱完全一致）");
        }

        ImGui.Spacing();
        ImGui.TextWrapped("判定方式：把名稱解析成怪物資料表 ID 後比對，不是即時比字串。若填的名稱對不上，該條不會生效。");
    }
}
