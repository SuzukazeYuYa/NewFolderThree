using System.Numerics;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// 分頁內的區塊標題與說明文字共用樣式：統一顏色、間距與縮排，
/// 讓各分頁的「分組」看起來一致，不改動任何控件順序。
/// </summary>
public static class FsdSection
{
    private static readonly Vector4 TitleColor = new(0.62f, 0.84f, 1f, 1f);
    private static readonly Vector4 HintColor = new(0.62f, 0.62f, 0.62f, 1f);
    private static readonly Vector4 GuideColor = new(0.62f, 0.84f, 1f, 0.16f);
    private const float BodyIndent = 14f;
    private static readonly Stack<Vector2> BodyStarts = new();

    /// <summary>區塊標題：上分隔線 + 主色標題 + 可選的右側灰色副標。</summary>
    public static void Header(string title, string? hint = null)
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextColored(TitleColor, title);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            ImGui.SameLine();
            ImGui.TextDisabled(hint);
        }
        ImGui.Spacing();
    }

    /// <summary>區塊內的次級分組標題：不畫分隔線，只留一個空行與主色小標，用來把同類控件綁在一起。</summary>
    public static void SubHeader(string title)
    {
        ImGui.Spacing();
        ImGui.TextColored(TitleColor, title);
    }

    /// <summary>次要說明：灰色、自動換行，避免長句把版面撐開。</summary>
    public static void Hint(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, HintColor);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>跟在同一行後面的短提示。</summary>
    public static void HintInline(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        ImGui.SameLine();
        ImGui.TextDisabled(text);
    }

    /// <summary>
    /// 縮排後的控件區，成對使用；區塊左側會畫一條淡色導引線，
    /// 讓「這段控件屬於上面哪個標題」一眼可見。
    /// </summary>
    public static void BeginBody(float indent = BodyIndent)
    {
        BodyStarts.Push(ImGui.GetCursorScreenPos());
        ImGui.Indent(indent);
    }

    public static void EndBody(float indent = BodyIndent)
    {
        if (BodyStarts.Count > 0)
        {
            Vector2 start = BodyStarts.Pop();
            Vector2 end = ImGui.GetCursorScreenPos();
            float x = start.X - indent * 0.5f;
            if (end.Y > start.Y + 1f)
                ImGui.GetWindowDrawList().AddLine(
                    new Vector2(x, start.Y), new Vector2(x, end.Y), ImGui.GetColorU32(GuideColor), 1f);
        }
        ImGui.Unindent(indent);
    }
}
