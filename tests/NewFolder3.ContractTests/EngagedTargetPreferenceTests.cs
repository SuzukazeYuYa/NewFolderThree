using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class EngagedTargetPreferenceTests
{
    public static void Run()
    {
        // 勾選、不在戰鬥中、允許拉怪：先打隊友已經開怪的目標。
        Assert(EngagedTargetPreference.ShouldAssist(true, false, true),
            "An enabled setting prefers an already-engaged target out of combat.");

        // 沒勾選時完全保持原本的選怪邏輯。
        Assert(!EngagedTargetPreference.ShouldAssist(false, false, true),
            "A disabled setting must never change target selection.");

        // 已經在戰鬥中由仇恨清單決定，撤退與過圖期間不介入。
        Assert(!EngagedTargetPreference.ShouldAssist(true, true, true),
            "In combat the hate list keeps owning the decision.");
        Assert(!EngagedTargetPreference.ShouldAssist(true, false, false),
            "Retreat and passage transit must stay untouched.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
