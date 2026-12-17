using System;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud
{
    /// <summary>
    /// Deep dungeon helper class for basic floor and dungeon detection.
    /// Hosts canonical boss-floor / passage-open rules shared between manual and FSD flows.
    /// Territory data is sourced from <see cref="DungeonCatalog"/>.
    /// </summary>
    public static class DeepDungeonHelper
    {
        public static bool IsInDeepDungeon()
        {
            return DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out _);
        }

        /// <summary>
        /// 目前是否在深宮裡。區域表對不上時仍以地宮導演存在為準，
        /// 避免熱重載／區域事件漏接後整個掛機被判定成「不在深宮」。
        /// </summary>
        public static bool IsInDeepDungeonNow() => IsInDeepDungeon() || HasDeepDungeonDirector();

        public static unsafe bool HasDeepDungeonDirector()
        {
            var eventFramework = EventFramework.Instance();
            return eventFramework != null && eventFramework->GetInstanceContentDeepDungeon() != null;
        }

        /// <summary>
        /// 直接讀目前地宮導演取得地宮編號與樓層；導演還沒提供編號時退回用區域對應的地宮。
        /// 熱重載、意外中斷後 DutyState 可能尚未對齊，現場接續需要這份即時資料。
        /// </summary>
        public static unsafe bool TryReadLiveDuty(out uint dungeonId, out int floor)
        {
            dungeonId = 0;
            floor = 0;
            var eventFramework = EventFramework.Instance();
            var deepDungeon = eventFramework != null ? eventFramework->GetInstanceContentDeepDungeon() : null;
            if (deepDungeon != null)
            {
                dungeonId = deepDungeon->DeepDungeonId;
                floor = deepDungeon->Floor;
            }
            if (dungeonId == 0 && DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out var dungeon))
                dungeonId = dungeon.DutyDungeonId;
            return dungeonId != 0 && floor > 0;
        }

        public static bool TryGetRecoveryPotionForCurrentDungeon(out uint itemId, out string potionName)
        {
            if (DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out var dungeon)
                && dungeon.RecoveryPotionItemId != 0)
            {
                itemId = dungeon.RecoveryPotionItemId;
                potionName = dungeon.RecoveryPotionName;
                return true;
            }

            itemId = 0;
            potionName = string.Empty;
            return false;
        }

        public static bool IsBossFloor(uint dungeonId, byte floor)
        {
            return DeepDungeonFloorClassifier.Classify(dungeonId, floor) == DeepDungeonFloorKind.Boss;
        }

        public static unsafe bool IsPassageOpen(InstanceContentDeepDungeon* dd)
        {
            try
            {
                return dd != null && dd->PassageProgress >= 11;
            }
            catch
            {
                return false;
            }
        }

		public static bool TryGetFloorRangeForCurrentTerritory(out int startFloor, out int endFloor)
		{
			startFloor = 0;
			endFloor = 0;
			uint territoryId = Service.ClientState.TerritoryType;

			if (DungeonCatalog.TryGetByTerritoryId(territoryId, out var dungeon)
			    && dungeon.TerritoryFloorRanges.TryGetValue(territoryId, out var range))
			{
				startFloor = range.startFloor;
				endFloor = range.endFloor;
				return true;
			}
			return false;
		}
    }
}
