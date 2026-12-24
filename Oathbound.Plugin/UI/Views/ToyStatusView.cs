using System;
using Dalamud.Bindings.ImGui;
using Oathbound.Plugin.Commands;

namespace Oathbound.Plugin.UI;

/// The Sub sees what the device is actually doing; the Owner sees an estimate from what they sent.
public static class ToyStatusView
{
    public static void DrawSub(ToyControlCommand toy, bool connected)
    {
        if (toy.CurrentStatus is { } s)
        {
            Status.Line(StatusKind.Info, $"振动强度 {s.IntensityPercent}% · {s.Description}{StepText(s)}");
            IconGlyph.WrappedDisabled($"由 {s.Source} 启动，已运行 {TimeText.Duration(Ms(s.ElapsedMs))}，{TimeText.Until(Ms(s.RemainingMs))} 自动停止");
        }
        else
            IconGlyph.WrappedDisabled(connected ? "空闲，未播放任何模式。" : "空闲，未连接玩具。");
    }

    public static void DrawOwner(OwnerToyEstimate? estimate, CommandMark? mark = null, string who = "你的服从者")
    {
        if (estimate is null)
            IconGlyph.WrappedDisabled("本次会话尚未向该服从者发送命令。");
        else if (estimate.IsStop)
            IconGlyph.WrappedDisabled($"上次发送：停止，{TimeText.Ago(Ms(Environment.TickCount64 - estimate.SentTicks))}。");
        else if (estimate.LikelyRunning)
            Status.Line(StatusKind.Info, $"可能仍在运行：{OwnerSummary(estimate)}，发送于 {TimeText.Ago(Ms(Environment.TickCount64 - estimate.SentTicks))}，{OwnerEnd(estimate)}");
        else
            IconGlyph.WrappedDisabled($"可能已结束：{OwnerSummary(estimate)}，发送于 {TimeText.Ago(Ms(Environment.TickCount64 - estimate.SentTicks))}。");
        Status.Line(CommandMarkText.Describe(mark, who, "玩具"));
        IconGlyph.HelpMarker(mark is null or { State: CommandConfirmation.Legacy }
            ? "根据你发送的命令推算，无法直接查看服从者的设备。"
            : "根据你发送且对方客户端未拒绝的命令推算，无法直接查看服从者的设备。");
    }

    /// Null hides the entry. The Sub's actual state wins when a client is both.
    public static (string Text, string Tooltip)? Dtr(ToyControlCommand toy, OwnerToyEstimate? estimate)
    {
        if (toy.CurrentStatus is { } s)
            return ($"玩具 {s.IntensityPercent}%", $"{s.Description}{StepText(s)}\n由 {s.Source} 启动\n自动停止时间：{TimeText.Until(Ms(s.RemainingMs))}");
        if (estimate is { LikelyRunning: true })
            return ($"服从者的玩具 {(estimate.IntensityPercent is { } i ? $"~{i}%" : "运行中")}",
                $"根据你发送的命令估算：{estimate.Description}\n{OwnerEnd(estimate)}\n你的客户端无法查看服从者的设备。");
        return null;
    }

    private static string StepText(ToyStatus s) =>
        s.StepCount > 1 ? $" （第 {s.StepIndex + 1}/{s.StepCount} 步{(s.Loop ? "，循环中" : "")}）" : "";

    private static string OwnerSummary(OwnerToyEstimate e) =>
        e.IntensityPercent is { } i && !e.Description.StartsWith("振动", StringComparison.Ordinal) ? $"{e.Description} ({i}%)" : e.Description;

    private static string OwnerEnd(OwnerToyEstimate e)
    {
        if (e.EndTicks is not { } end) return "运行至停止";
        var left = Ms(end - Environment.TickCount64);
        return e.EndIsExact ? $"{TimeText.Until(left)} 结束" : $"将在 {TimeText.Duration(left)} 内停止";
    }

    private static TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms));
}
