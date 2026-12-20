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
        if (ImGui.Checkbox("启用怪物黑名单##blacklistEnabled", ref enabled))
        {
            farming.AutoAttackBlacklistEnabled = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("名单内的怪没有仇恨时不选中、不攻击、也不挑衅拉怪；\n被它或队友的战斗带进仇恨后照常还手。首领楼层不受影响。");

        var names = farming.AutoAttackBlacklist ??= new List<string>();

        ImGui.Spacing();
        ImGui.SetNextItemWidth(240);
        ImGui.InputTextWithHint("##blacklistDraft", "输入怪物名称后按新增", ref _blacklistDraft, 200);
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
        ImGui.TextDisabled($"名单（{names.Count}）");
        if (names.Count == 0)
            FsdSection.Hint("名单为空；没有条目时不会过滤任何怪。");

        int removeAt = -1;
        for (int i = 0; i < names.Count; i++)
        {
            ImGui.PushID(i);

            string name = names[i] ?? string.Empty;
            ImGui.SetNextItemWidth(240);
            if (ImGui.InputText("##blacklistName", ref name, 200))
                names[i] = name;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

            ImGui.SameLine();
            if (ImGui.Button($"删除##blacklistRemove{i}")) removeAt = i;

            ImGui.PopID();
        }

        if (removeAt >= 0)
        {
            names.RemoveAt(removeAt);
            _settings.Save();
        }

        ImGui.Spacing();

        var (resolved, total) = AutoAttackBlacklistNames.Coverage(names);
        bool allResolved = total > 0 && resolved >= total;
        if (total == 0)
        {
            ImGui.TextColored(BlacklistOkColor, "尚未新增任何名称");
        }
        else
        {
            ImGui.TextColored(allResolved ? BlacklistOkColor : BlacklistWarnColor,
                allResolved
                    ? $"已匹配全部 {total} 条名称"
                    : $"已匹配 {resolved} / {total} 条，其余名称在本机数据表找不到（需与游戏内名称完全一致）");
        }

        FsdSection.Hint("判定方式：把名称解析成怪物数据表 ID 后比对，不是即时比字符串。若填的名称对不上，该条不会生效。");
    }
}
