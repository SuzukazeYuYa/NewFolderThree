using DeepDungeon.Fsd.Core;
using Lumina.Excel;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// 把使用者填的怪物名稱解析成 <c>BNpcName</c> 的 RowId（也就是 <c>IBattleChara.NameId</c>）。
/// 只有輸入字串變更時才重建，避免每幀掃表。
/// </summary>
internal static class AutoAttackBlacklistNames
{
    private static string _source = "\0";
    private static HashSet<uint> _nameIds = new();

    internal static bool IsListed(string? raw, uint nameId)
    {
        if (nameId == 0) return false;
        return Resolve(raw).Contains(nameId);
    }

    private static HashSet<uint> Resolve(string? raw)
    {
        string source = raw ?? string.Empty;
        if (string.Equals(source, _source, StringComparison.Ordinal)) return _nameIds;

        _source = source;
        _nameIds = new HashSet<uint>();
        var wanted = new HashSet<string>(AutoStopNames.Split(raw), StringComparer.OrdinalIgnoreCase);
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

