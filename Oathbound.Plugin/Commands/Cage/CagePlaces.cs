using FFXIVClientStructs.FFXIV.Client.Game;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.Commands;

/// Reads where the local character is, as a cage place. A house is identified by
/// HousingManager.GetCurrentIndoorHouseId, whose id packs world, territory, ward, plot and apartment room.
public static class CagePlaces
{
    /// Null with a reason when this spot can't hold a cage.
    public static CagePlace? Capture(out string label, out string? error)
    {
        label = "";
        error = null;
        var player = Plugin.ObjectTable.LocalPlayer;
        var territory = Plugin.ClientState.TerritoryType;
        if (player is null || territory == 0)
        {
            error = "无法读取当前位置，请在加载完成后重试。";
            return null;
        }
        if (TeleportDestinations.InDuty() || TeleportDestinations.IsInnRoom(territory))
        {
            error = "无法在副本、旅馆房间或其他独立区域放置笼子。";
            return null;
        }

        var place = Current();
        if (place is null)
        {
            error = TeleportDestinations.IsInsideHousing()
                ? "无法区分此处的房屋或公寓，请进入室内重试。"
                : "无法读取当前位置，请稍后重试。";
            return null;
        }
        label = Describe(place);
        return place;
    }

    /// The place of whichever kind the character is in, or null if it can't be read or isn't a cage place.
    public static unsafe CagePlace? Current()
    {
        var territory = Plugin.ClientState.TerritoryType;
        if (Plugin.ObjectTable.LocalPlayer is not { } player || territory == 0 || TeleportDestinations.InDuty())
            return null;

        if (TeleportDestinations.IsInsideHousing())
        {
            var housing = HousingManager.Instance();
            if (housing == null)
                return null;
            ulong id = housing->GetCurrentIndoorHouseId();
            return id is 0 or ulong.MaxValue ? null : new CagePlace { Kind = CagePlaceKind.House, HouseId = id };
        }
        if (TeleportDestinations.IsResidentialArea(territory))
        {
            if (TeleportDestinations.CurrentWard() is not { } ward)
                return null;
            return new CagePlace
            {
                Kind = CagePlaceKind.Ward,
                WorldId = player.CurrentWorld.RowId,
                Territory = territory,
                Ward = ward.Ward,
                Subdivision = ward.Subdivision,
            };
        }
        return new CagePlace { Kind = CagePlaceKind.Territory, Territory = territory };
    }

    public static bool IsIn(CagePlace place) => Current() is { } here && here.SameAs(place);

    /// An apartment has no plot entrance to travel to, so it can't be brought to.
    public static bool IsApartment(CagePlace place) => place.Kind == CagePlaceKind.House && ((HouseId)place.HouseId).IsApartment;

    public static string Describe(CagePlace place)
    {
        var territories = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
        switch (place.Kind)
        {
            case CagePlaceKind.Territory:
                return territories.GetRowOrDefault(place.Territory)?.PlaceName.ValueNullable?.Name.ExtractText() is { Length: > 0 } name ? name : $"区域 {place.Territory}";
            case CagePlaceKind.Ward:
                var district = territories.GetRowOrDefault(place.Territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "住宅区";
                var world = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(place.WorldId)?.Name.ExtractText() ?? "";
                return $"{district} 第 {place.Ward} 区{(place.Subdivision ? "（扩建区）" : "")}{(world.Length > 0 ? $", {world}" : "")}";
            default:
                HouseId house = place.HouseId;
                var houseWorld = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(house.WorldId)?.Name.ExtractText() ?? "";
                var where = house.IsApartment
                    ? $"第 {house.WardIndex + 1} 区，公寓 {house.RoomNumber}"
                    : $"第 {house.WardIndex + 1} 区 {house.PlotIndex + 1} 号地{(house.RoomNumber > 0 ? $" {house.RoomNumber} 号房间" : "")}";
                return $"房屋：{where}{(houseWorld.Length > 0 ? $", {houseWorld}" : "")}";
        }
    }
}
