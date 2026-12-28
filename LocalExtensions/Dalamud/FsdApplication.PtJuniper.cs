using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public void DrawPtJuniperSettings()
    {
        bool enabled = _settings.Farming.PtPoisonfruitNoWaste;
        if (ImGui.Checkbox("不浪费杜松香·宿命（全层秒杀）##ptPoisonfruitNoWaste", ref enabled))
        {
            _settings.Farming.PtPoisonfruitNoWaste = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("朝圣交错路普通层：当距离目标层数不超过持有「杜松香·宿命」数量时，进入每层后自动使用 1 个。\n" +
                "例：目标 30 层，当前 27 层且有 3 个 → 27、28、29 层各使用 1 个；\n" +
                "剩余 2 层且有 2 个 → 这两层各使用 1 个；剩余 1 层且有 1 个 → 使用最后 1 个。\n" +
                "开启后会保留「杜松香·宿命」，不会在距离目标尚远时提前消耗。");
        FsdSection.Hint("仅朝圣交错路生效，按本机设置执行；组队时由可操作共享道具的队员消耗。");

        bool mazerootDirect = _settings.Farming.PtMazerootDirectUse;
        if (ImGui.Checkbox("敏慧直接使用（有就立即用）##ptMazerootDirectUse", ref mazerootDirect))
        {
            _settings.Farming.PtMazerootDirectUse = mazerootDirect;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("朝圣交错路普通层：进入该层后只要持有可用的「杜松香·敏慧」就立即使用 1 个，\n" +
                "不再等待感知真相、安全距离或流程模式等旧条件。每层最多使用 1 个，逐层用完。");
        FsdSection.Hint("敏慧直接使用会优先于旧的自动感知/开门逻辑消耗敏慧，默认关闭。");
    }
}
