namespace NewFolderThree;

internal static class ProductIdentity
{
    public const string DisplayName = InternalName;
    public const string InternalName = "NewFolderThree";
    public const string Command = "/newfolderthree";

    /// <summary>短命令別名，行為與 <see cref="Command"/> 完全相同，只是鍵入省事。</summary>
    public const string CommandAlias = "/nft";
    public const string HostIdentity = InternalName + ".Plugin";

    // 發佈流程：提交代碼 -> 取該提交的 git 短哈希填入 BuildCommit -> build -> 還原本行，
    // 讓工作區回到 0 變更；UI 顯示的即「上游版本號 + 本次 build 所用的 fork 提交」。
    public const string BuildCommit = "0000000";

    public static string VersionLine =>
        $"当前版本：{typeof(ProductIdentity).Assembly.GetName().Version?.ToString() ?? "未知"} - {BuildCommit}";
}
