namespace Oathbound.Plugin.Commands;

/// Why the Sub's client refused an Owner command. Category-level only: the Sub's settings and aliases stay theirs.
public enum RefusalCode
{
    Permission,
    Unknown,
    Unconfirmed,
    Caged,
    Unavailable,
    Unsupported,
    Failed,
    Other,
}

public static class RefusalCodes
{
    public static string ToWire(this RefusalCode code) => code switch
    {
        RefusalCode.Permission => "permission",
        RefusalCode.Unknown => "unknown",
        RefusalCode.Unconfirmed => "unconfirmed",
        RefusalCode.Caged => "caged",
        RefusalCode.Unavailable => "unavailable",
        RefusalCode.Unsupported => "unsupported",
        RefusalCode.Failed => "failed",
        _ => "other",
    };

    /// A code this version doesn't know reads as Other, so a newer Sub's receipt still resolves.
    public static RefusalCode FromWire(string word) => word.ToLowerInvariant() switch
    {
        "permission" => RefusalCode.Permission,
        "unknown" => RefusalCode.Unknown,
        "unconfirmed" => RefusalCode.Unconfirmed,
        "caged" => RefusalCode.Caged,
        "unavailable" => RefusalCode.Unavailable,
        "unsupported" => RefusalCode.Unsupported,
        "failed" => RefusalCode.Failed,
        _ => RefusalCode.Other,
    };

    /// Follows "refused, ".
    public static string ToOwnerText(this RefusalCode code) => code switch
    {
        RefusalCode.Permission => "对方未开启此权限",
        RefusalCode.Unknown => "未匹配对方的别名或命令",
        RefusalCode.Unconfirmed => "对方尚未确认你发送命令时使用的角色",
        RefusalCode.Caged => "对方在笼中，无法执行",
        RefusalCode.Unavailable => "对方缺少所需插件",
        RefusalCode.Unsupported => "对方的 Oathbound 版本无法识别",
        RefusalCode.Failed => "对方执行失败",
        _ => "未在对方客户端生效",
    };

    public static RefusalCode ToRefusalCode(this TeleportRefusal code) => code switch
    {
        TeleportRefusal.Caged => RefusalCode.Caged,
        TeleportRefusal.Permission => RefusalCode.Permission,
        TeleportRefusal.Setup => RefusalCode.Unavailable,
        _ => RefusalCode.Other,
    };
}
