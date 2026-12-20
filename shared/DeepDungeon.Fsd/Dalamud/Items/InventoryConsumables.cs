using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Items;

/// <summary>
/// 扫背包（Inventory1–4）里可用的「药品」与「食物」，供食药设置下拉选择。
/// 药品取 ItemUICategory 44（Medicine），食物取 46（Meal）；
/// 某个分类在本机数据表里对不上时退回「背包内所有可使用物品」，避免选单空着。
/// </summary>
internal static class InventoryConsumables
{
    private const uint MedicineCategory = 44;
    private const uint MealCategory = 46;
    private const uint HqOffset = 1_000_000u;

    internal readonly record struct Entry(uint RawItemId, uint BaseItemId, bool Hq, string Name, int Count)
    {
        public bool IsHq => Hq;
    }

    public static bool IsHq(uint rawItemId) => rawItemId >= HqOffset;

    public static uint BaseId(uint rawItemId) => rawItemId >= HqOffset ? rawItemId - HqOffset : rawItemId;

    public static unsafe List<Entry> Collect(bool food, IReadOnlyCollection<uint> excludedBaseIds)
    {
        var byId = new Dictionary<uint, Entry>();
        var fallback = new Dictionary<uint, Entry>();
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null) return [];

            var sheet = Service.DataManager.GetExcelSheet<Item>();
            if (sheet == null) return [];

            InventoryType[] bags =
            [
                InventoryType.Inventory1, InventoryType.Inventory2,
                InventoryType.Inventory3, InventoryType.Inventory4
            ];
            uint wanted = food ? MealCategory : MedicineCategory;

            foreach (var bag in bags)
            {
                var container = manager->GetInventoryContainer(bag);
                if (container == null || !container->IsLoaded) continue;

                for (int slot = 0; slot < container->Size; slot++)
                {
                    var item = container->GetInventorySlot(slot);
                    if (item == null) continue;

                    uint rawId = item->ItemId;
                    int quantity = item->Quantity;
                    if (rawId == 0 || quantity <= 0) continue;

                    uint baseId = BaseId(rawId);
                    if (excludedBaseIds.Contains(baseId)) continue;

                    var row = sheet.GetRow(baseId);
                    if (row.RowId == 0) continue;

                    string name = row.Name.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var entry = new Entry(rawId, baseId, rawId >= HqOffset, name, quantity);
                    Accumulate(fallback, entry);

                    if (row.ItemUICategory.RowId == wanted)
                        Accumulate(byId, entry);
                }
            }
        }
        catch (Exception ex)
        {
            Service.Log.Debug($"[Consumables] Inventory scan failed: {ex.Message}");
        }

        var result = byId.Count > 0 ? byId : fallback;
        var list = new List<Entry>(result.Values);
        list.Sort((a, b) =>
        {
            int byName = string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            return byName != 0 ? byName : b.Count.CompareTo(a.Count);
        });
        return list;
    }

    public static string Describe(uint rawItemId)
    {
        if (rawItemId == 0) return "未选择";
        uint baseId = BaseId(rawItemId);
        var row = Service.DataManager.GetExcelSheet<Item>()?.GetRow(baseId);
        string name = row is { RowId: > 0 } resolved ? resolved.Name.ToString() : $"物品 {baseId}";
        return IsHq(rawItemId) ? $"{name}（HQ）" : name;
    }

    private static void Accumulate(Dictionary<uint, Entry> map, Entry entry)
    {
        // 同名物品可能同时有 NQ/HQ 堆叠：按 raw id 合并数量，显示时保留 HQ 标记。
        if (map.TryGetValue(entry.RawItemId, out var existing))
            map[entry.RawItemId] = existing with { Count = existing.Count + entry.Count };
        else
            map[entry.RawItemId] = entry;
    }
}
