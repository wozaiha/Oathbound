namespace Oathbound.Plugin.Commands;

/// Why a Teleport or leash journey didn't bring the Sub to the Owner. Only this code reaches the Owner; the Sub's
/// own message names the exact cause.
public enum TeleportRefusal
{
    Setup,
    Permission,
    Busy,
    Caged,
    NoAetheryte,
    Interior,
    Travel,
    NoPath,
    Stopped,
    Other,
}

/// Which journeys report their end to the Owner: only Owner and Leash ones do.
public enum JourneyOrigin { Owner, Leash, Cage }

public static class TeleportRefusalExtensions
{
    public static string ToNoticeWord(this TeleportRefusal code) => code switch
    {
        TeleportRefusal.Setup => "setup",
        TeleportRefusal.Permission => "permission",
        TeleportRefusal.Busy => "busy",
        TeleportRefusal.Caged => "caged",
        TeleportRefusal.NoAetheryte => "noaetheryte",
        TeleportRefusal.Interior => "interior",
        TeleportRefusal.Travel => "travel",
        TeleportRefusal.NoPath => "nopath",
        TeleportRefusal.Stopped => "stopped",
        _ => "other",
    };

    public static TeleportRefusal FromNoticeWord(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "setup" => TeleportRefusal.Setup,
        "permission" => TeleportRefusal.Permission,
        "busy" => TeleportRefusal.Busy,
        "caged" => TeleportRefusal.Caged,
        "noaetheryte" => TeleportRefusal.NoAetheryte,
        "interior" => TeleportRefusal.Interior,
        "travel" => TeleportRefusal.Travel,
        "nopath" => TeleportRefusal.NoPath,
        "stopped" => TeleportRefusal.Stopped,
        _ => TeleportRefusal.Other,
    };

    /// Completes both "Couldn't bring {Sub} to you: ..." and "{Sub}'s leash is paused: ...".
    public static string ToOwnerText(this TeleportRefusal code) => code switch
    {
        TeleportRefusal.Setup => "对方缺少传送所需的 Lifestream 或 vnavmesh。",
        TeleportRefusal.Permission => "对方目前未允许传送。",
        TeleportRefusal.Busy => "对方正忙（战斗、副本或移动中）。",
        TeleportRefusal.Caged => "对方在笼中。",
        TeleportRefusal.NoAetheryte => "对方未在你所在区域激活以太之光。",
        TeleportRefusal.Interior => "你在房屋内，请先到室外。",
        TeleportRefusal.Travel => "对方途中移动失败。",
        TeleportRefusal.NoPath => "对方找不到通往你所在位置的路径。",
        TeleportRefusal.Stopped => "对方停止了移动。",
        _ => "对方执行失败。",
    };
}
