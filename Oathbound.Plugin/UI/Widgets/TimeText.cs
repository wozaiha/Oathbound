using System;
using Oathbound.Plugin.Commands;

namespace Oathbound.Plugin.UI;

/// Every time shown in the UI: "1h 30m", "1h 30m left", "in 1h 30m", "5m ago", or a local short date and time.
public static class TimeText
{
    public static string Duration(TimeSpan span) => RestraintLock.Format(span);

    public static string Duration(long seconds) => RestraintLock.Format(TimeSpan.FromSeconds(Math.Max(0, seconds)));

    public static string Left(TimeSpan span) => $"剩余 {Duration(span)}";

    public static string Left(DateTime endsAtUtc) => Left(endsAtUtc - DateTime.UtcNow);

    /// Null when there's no end, so callers can fall back with `??`.
    public static string? Left(DateTime? endsAtUtc) => endsAtUtc is { } end ? Left(end) : null;

    public static string Left(long endsAtUnixSeconds) => Left(DateTimeOffset.FromUnixTimeSeconds(endsAtUnixSeconds) - DateTimeOffset.UtcNow);

    public static string Until(TimeSpan span) => span <= TimeSpan.Zero ? "现在" : $"{Duration(span)} 后";

    public static string Until(DateTime atUtc) => Until(atUtc - DateTime.UtcNow);

    public static string Until(long atUnixSeconds) => Until(DateTimeOffset.FromUnixTimeSeconds(atUnixSeconds) - DateTimeOffset.UtcNow);

    /// Whole minutes: seconds only add noise to something in the past.
    public static string Ago(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) ? "刚刚" : $"{Duration(TimeSpan.FromMinutes(Math.Floor(span.TotalMinutes)))} 前";

    public static string Ago(DateTimeOffset at) => Ago(DateTimeOffset.UtcNow - at);

    public static string Ago(DateTime atUtc) => Ago(DateTime.UtcNow - atUtc);

    /// 0 is the unset value.
    public static string Ago(long unixSeconds) => unixSeconds <= 0 ? "从未" : Ago(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

    public static string Date(DateTimeOffset at) => at.ToLocalTime().ToString("g");

    public static string Date(DateTime utc) => Date(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));

    public static string Date(long unixSeconds) => Date(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));
}
