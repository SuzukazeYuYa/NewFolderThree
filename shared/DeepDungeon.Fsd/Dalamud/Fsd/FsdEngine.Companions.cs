using global::Dalamud.Bindings.ImGui;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private DateTime _nextCompanionCheck;
    private bool _palantirInstalled;
    private readonly string[] _recoveryPotionNames = new string[DungeonCatalog.All.Length];
    private readonly int?[] _recoveryPotionCounts = new int?[DungeonCatalog.All.Length];

    public void DrawCompanionSettings()
    {
        RefreshCompanionData();
        ImGui.TextDisabled("探索配套");
        if (ImGui.BeginTable("##FsdCompanions", 3, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("##Name", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("##Provider", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("##Status", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("未安装").X);
            DrawCompanionRow("Palantir", "", _palantirInstalled);
            ImGui.EndTable();
        }
    }

    /// <summary>各深宫恢复药持有数量，供「恢复设置」分页显示。</summary>
    public void DrawRecoveryPotionCounts()
    {
        RefreshCompanionData();
        // 固定排版：列宽按内容定死，表格不随窗口宽度拉伸，数量列位置始终不变。
        if (ImGui.BeginTable("##FsdRecoveryPotions", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("##Potion", ImGuiTableColumnFlags.WidthFixed, PotionNameColumnWidth);
            ImGui.TableSetupColumn("##Count", ImGuiTableColumnFlags.WidthFixed, PotionCountColumnWidth);
            for (int i = 0; i < _recoveryPotionCounts.Length; i++)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(_recoveryPotionNames[i]);
                ImGui.TableSetColumnIndex(1);
                if (_recoveryPotionCounts[i] is int count)
                {
                    if (count < 20)
                        DrawRightAlignedCell(count.ToString(), new Vector4(0.95f, 0.45f, 0.45f, 1));
                    else
                        DrawRightAlignedCell(count.ToString(), null);
                }
                else
                    DrawRightAlignedCell("-", null);
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        ImGui.TextDisabled("数量低于 20 会标红；「-」表示未登录角色或读取失败。");
    }

    private void RefreshCompanionData()
    {
        if (DateTime.UtcNow < _nextCompanionCheck)
            return;

        _nextCompanionCheck = DateTime.UtcNow.AddSeconds(1);
        _palantirInstalled = false;
        foreach (var plugin in Service.PluginInterface.InstalledPlugins)
        {
            _palantirInstalled |= Matches(plugin.InternalName, "Palantir");
        }
        for (int i = 0; i < DungeonCatalog.All.Length; i++)
        {
            var dungeon = DungeonCatalog.All[i];
            var item = ItemManager.GetOrRegister(dungeon.RecoveryPotionItemId);
            _recoveryPotionNames[i] = item.IsValid ? item.Name : dungeon.RecoveryPotionName;
            _recoveryPotionCounts[i] = Service.LocalPlayer != null &&
                DeepDungeonLootTracker.TryGetItemCount(dungeon.RecoveryPotionItemId, out int count, out _)
                ? count : null;
        }
    }

    private static bool Matches(string value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>恢复药名称列宽度：容纳四种药剂名，不随窗口变化。</summary>
    private const float PotionNameColumnWidth = 200f;

    /// <summary>数量列宽度：固定数字区，让数值右端始终对齐。</summary>
    private const float PotionCountColumnWidth = 48f;

    /// <summary>把数字画到单元格右侧（右对齐），并可选着色。</summary>
    private static void DrawRightAlignedCell(string text, Vector4? color)
    {
        float padding = ImGui.GetStyle().CellPadding.X;
        float available = ImGui.GetContentRegionAvail().X;
        float width = ImGui.CalcTextSize(text).X;
        float offset = available - width - padding;
        if (offset > 0f)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);

        if (color is { } value)
            ImGui.TextColored(value, text);
        else
            ImGui.TextUnformatted(text);
    }

    private static void DrawCompanionRow(string name, string provider, bool? installed)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.TextUnformatted(name);
        ImGui.TableSetColumnIndex(1);
        ImGui.TextUnformatted(provider);
        ImGui.TableSetColumnIndex(2);
        if (installed.HasValue)
            ImGui.TextColored(installed.Value ? new Vector4(0.45f, 0.85f, 0.6f, 1) : new Vector4(0.95f, 0.45f, 0.45f, 1), installed.Value ? "已安装" : "未安装");
        else
            ImGui.TextUnformatted("-");
    }
}
