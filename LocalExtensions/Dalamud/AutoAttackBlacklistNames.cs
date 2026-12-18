using Lumina.Excel;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// 把使用者逐條填的怪物名稱解析成 <c>BNpcName</c> 的 RowId（也就是 <c>IBattleChara.NameId</c>）。
/// 只有整份名單變更時才重建，避免每幀掃表。
/// </summary>
internal static class AutoAttackBlacklistNames
{
    private static string _source = "\0";
    private static HashSet<uint> _nameIds = new();

    internal static bool IsListed(IReadOnlyList<string>? names, uint nameId)
    {
        if (nameId == 0) return false;
        return Resolve(names).Contains(nameId);
    }

    /// <summary>名單中有幾條名稱在表裡找得到，供 UI 顯示。</summary>
    internal static (int Resolved, int Total) Coverage(IReadOnlyList<string>? names)
    {
        int total = 0;
        if (names != null)
            for (int i = 0; i < names.Count; i++)
                if (!string.IsNullOrWhiteSpace(names[i])) total++;
        return (Resolve(names).Count, total);
    }

    private static HashSet<uint> Resolve(IReadOnlyList<string>? names)
    {
        string source = names == null ? string.Empty : string.Join('\u0001', names);
        if (string.Equals(source, _source, StringComparison.Ordinal)) return _nameIds;

        _source = source;
        _nameIds = new HashSet<uint>();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (names != null)
            for (int i = 0; i < names.Count; i++)
                if (!string.IsNullOrWhiteSpace(names[i])) wanted.Add(names[i].Trim());
        if (wanted.Count == 0) return _nameIds;

        try
        {
            var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>();
            if (sheet == null) return _nameIds;
            for (int i = 1; i < sheet.Count; i++)
            {
                var row = sheet.GetRowOrDefault((uint)i);
                if (row == null) continue;
                if (!wanted.Contains(row.Value.Singular.ExtractText())) continue;
                _nameIds.Add((uint)i);
            }
        }
        catch (Exception ex)
        {
            try { Service.Log.Warning($"[Blacklist] 名稱解析失敗：{ex.Message}"); } catch { }
        }

        return _nameIds;
    }
}
