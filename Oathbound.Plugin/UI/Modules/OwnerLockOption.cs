using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// Which choices a lock control offers: restraints (timer, key, struggle), gestures (a hold), titles and moodles
/// (until cleared or timed) and outfits (also "not locked").
public enum LockKind
{
    Restraint,
    Gesture,
    OwnerLock,
    Outfit,
}

/// Inline continues the current row (list rows); Stacked puts each setting on its own labelled line.
public enum LockLayout
{
    Inline,
    Stacked,
}

/// What a restraint lock control offers beside the timer: a key, and a struggle setting where the command carries one.
public enum LockExtras
{
    None,
    Key,
    KeyAndStruggle,
}

/// One command's lock settings as a lock control edits them. `NotLocked` is an outfit sent as `outfit wear`.
public record struct LockSettings(int? Seconds, string? Key = null, StruggleLevel Struggle = StruggleLevel.None, int PenaltyMinutes = 0,
    bool NotLocked = false);

/// Owner-side picker for the `lockfor:<seconds>` option, saved per command. Permanent (null) sends the command unchanged.
/// On a gesture the same option is a hold in seconds rather than a lock in minutes; on a title, outfit or moodle it's
/// how long that stays locked on the Sub before it comes off.
public static class OwnerLockOption
{
    private const string CastPrefix = "customtrigger cast ";
    private const string GesturePrefix = "gesture ";
    private static readonly string[] ModeNames = ["永久", "定时"];
    private static readonly string[] GestureModeNames = ["直到停止", "定时"];
    private static readonly string[] OwnerLockModeNames = ["直到清除", "定时"];
    private static readonly string[] OutfitModeNames = ["未锁定", "直到清除", "定时"];
    private const string OutfitLockPrefix = "outfit lock ";
    private const string OutfitWearPrefix = "outfit wear ";
    private static readonly string[] OwnerLockPrefixes = ["title create ", "title style ", "outfit lock ", "outfit wear ", "moodle apply ", $"moodle {CustomMoodle.CustomWord} "];
    private const int DefaultTimedMinutes = 30;
    private const int DefaultHoldSeconds = 30;

    public static bool IsGesture(string command)
    {
        var trimmed = command.Trim();
        return trimmed.StartsWith(GesturePrefix, StringComparison.OrdinalIgnoreCase)
            && !trimmed[GesturePrefix.Length..].Trim().Equals(CommandComposer.StopGestureWord, StringComparison.OrdinalIgnoreCase);
    }

    /// A title, outfit or moodle the Owner puts on, which a timer locks for a while and then takes off.
    public static bool IsOwnerLock(string command)
    {
        var trimmed = command.Trim();
        return OwnerLockPrefixes.Any(p => trimmed.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    public static bool Accepts(string command)
    {
        if (IsGesture(command) || IsOwnerLock(command))
            return true;
        var trimmed = command.Trim();
        if (trimmed.StartsWith("restraint lock ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("restraint catalog ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("restraint wear ", StringComparison.OrdinalIgnoreCase))
            return true;

        // A bundle with no restraint action would lock nothing.
        return trimmed.StartsWith(CastPrefix, StringComparison.OrdinalIgnoreCase)
            && CustomTriggerCommand.TryParseCastCommand(trimmed[CastPrefix.Length..], out _, out var actions)
            && actions.Any(a => a.Kind == CustomTriggerActionKind.Restraint);
    }

    /// `key` is the Owner's password; a fresh salt is drawn for every send.
    public static string Apply(string command, int? lockSeconds, string? key = null)
    {
        if (!Accepts(command))
            return command;
        if (IsGesture(command))
            return lockSeconds is { } hold ? LockTimerOption.InsertSeconds(command, ClampHold(hold)) : command;
        if (IsOwnerLock(command))
            return RestraintLock.FromSeconds(lockSeconds).Seconds is { } lockFor ? LockTimerOption.InsertSeconds(command, lockFor) : command;
        var restraintLock = RestraintLock.FromSeconds(lockSeconds);
        if (RestraintKey.IsValidPassword(key))
            restraintLock = restraintLock.WithKey(RestraintKey.ToWire(key!));
        return LockTimerOption.Insert(command, restraintLock);
    }

    /// Null when Permanent or not applicable.
    public static string? DescribeFavorite(QuickCommand cmd)
    {
        if (!Accepts(cmd.Command))
            return null;
        var keyed = !IsGesture(cmd.Command) && !IsOwnerLock(cmd.Command) && RestraintKey.IsValidPassword(cmd.FavoriteLockKey);
        if (cmd.FavoriteLockSeconds is not { } seconds)
            return keyed ? "带钥匙" : null;
        return IsGesture(cmd.Command) ? $"保持 {TimeText.Duration(TimeSpan.FromSeconds(ClampHold(seconds)))}"
            : $"锁定 {TimeText.Duration(RestraintLock.FromSeconds(seconds).Duration!.Value)}{(keyed ? "，带钥匙" : "")}";
    }

    private static int ClampHold(int seconds) => Math.Clamp(seconds, GestureCommand.MinHoldSeconds, GestureCommand.MaxHoldSeconds);

    public static bool IsOutfit(string command)
    {
        var trimmed = command.Trim();
        return trimmed.StartsWith(OutfitLockPrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(OutfitWearPrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static LockKind KindOf(string command) =>
        IsGesture(command) ? LockKind.Gesture : IsOutfit(command) ? LockKind.Outfit : IsOwnerLock(command) ? LockKind.OwnerLock : LockKind.Restraint;

    /// The command text stays the source of truth: `outfit wear` with no timer is the only "not locked" outfit.
    public static bool IsOutfitNotLocked(QuickCommand cmd) =>
        cmd.LockSeconds is null && cmd.Command.Trim().StartsWith(OutfitWearPrefix, StringComparison.OrdinalIgnoreCase);

    public static LockSettings SettingsOf(QuickCommand cmd) => new(cmd.LockSeconds, cmd.LockKey, cmd.Struggle, cmd.StrugglePenaltyMinutes,
        cmd.Command.Trim().StartsWith(OutfitWearPrefix, StringComparison.OrdinalIgnoreCase));

    /// An outfit's "not locked" is written back as its verb, so an outfit that never changed sends the same text.
    public static void Store(QuickCommand cmd, LockSettings settings)
    {
        cmd.LockSeconds = settings.Seconds;
        cmd.LockKey = settings.Key;
        cmd.Struggle = settings.Struggle;
        cmd.StrugglePenaltyMinutes = settings.PenaltyMinutes;
        if (!IsOutfit(cmd.Command) || settings.NotLocked == SettingsOf(cmd).NotLocked)
            return;
        var trimmed = cmd.Command.Trim();
        cmd.Command = (settings.NotLocked ? OutfitWearPrefix : OutfitLockPrefix) + trimmed[OutfitLockPrefix.Length..];
    }

    private const string GestureHelpText = "直到停止：循环动画或姿势会将服从者固定在原地，直到你发送停止命令。单次动画会在播放结束后解除。定时：指定时间后停止动画并恢复移动。旧版插件会拒绝定时命令。";

    private const string OwnerLockHelpText = "直到清除：保持锁定，直到你清除或服从者紧急停止。定时：到期后自动移除称号或状态，套装恢复为原外观。离线期间继续计时。旧版插件会忽略定时命令。";

    private const string OutfitHelpText = "未锁定：服从者可自由换装。直到清除：保持锁定，直到你解锁或服从者紧急停止。定时：到期后自动恢复原外观，离线期间继续计时。旧版插件会忽略定时命令。";

    private const string HelpText = "永久：持续锁定，直到你解除束缚或服从者紧急停止。定时：到期后自动解除，离线期间继续计时。再次发送束缚命令会替换计时器。旧版插件会忽略整条定时命令。";

    private static float InlineFieldWidth => Layout.Scaled(100f);

    /// Wide enough for its longest choice plus the arrow, whatever the font size.
    private static float ModeComboWidth(string[] names) =>
        names.Max(n => ImGui.CalcTextSize(n).X) + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetFrameHeight();

    private const string StruggleHelpText = "允许服从者尝试挣脱。每次尝试掷骰一次，尝试之间需等待。成功后解除束缚并通知你。旧版插件不支持挣扎。";

    private const string KeyHelpText = "可选钥匙（4 至 20 个字符）。服从者可输入钥匙解锁此束缚，你会收到通知。钥匙不会显示在聊天中，但过短的钥匙可能被对方从本地文件中推断出来。";

    /// Saves straight onto `cmd`: lock settings on a saved command are send options, not drafts.
    public static void DrawInline(string id, QuickCommand cmd, PluginConfig config) => DrawSaved(id, cmd, config, LockLayout.Inline);

    /// The same settings as DrawInline, one labeled line each.
    public static void DrawStacked(string id, QuickCommand cmd, PluginConfig config) => DrawSaved(id, cmd, config, LockLayout.Stacked);

    private static void DrawSaved(string id, QuickCommand cmd, PluginConfig config, LockLayout layout)
    {
        var settings = SettingsOf(cmd);
        if (!Draw(id, ref settings, KindOf(cmd.Command), layout, RestraintStruggle.Accepts(cmd.Command) ? LockExtras.KeyAndStruggle : LockExtras.Key))
            return;
        Store(cmd, settings);
        config.Save();
    }

    /// The one lock control. Returns true when anything changed. `extras` only applies to restraints.
    public static bool Draw(string id, ref LockSettings settings, LockKind kind, LockLayout layout, LockExtras extras = LockExtras.KeyAndStruggle)
    {
        var before = settings;
        var restraint = kind == LockKind.Restraint && extras != LockExtras.None;
        var struggle = restraint && extras == LockExtras.KeyAndStruggle;
        var stacked = layout == LockLayout.Stacked;
        var labelWidth = 0f;
        if (stacked)
        {
            string[] labels = [kind == LockKind.Gesture ? "按住" : "锁定", "按键", "挣扎"];
            labelWidth = labels.Take(restraint ? struggle ? 3 : 2 : 1).Max(l => ImGui.CalcTextSize(l).X) + ImGui.GetStyle().ItemSpacing.X * 2;
            StackedLabel(labels[0], labelWidth);
        }

        DrawMode(id, ref settings, kind, stacked ? FirstThenSameLine() : Layout.ContinueRowOrWrap);
        if (!restraint)
            return settings != before;

        if (stacked)
            StackedLabel("按键", labelWidth);
        else
            Layout.ContinueRowOrWrap(InlineFieldWidth);
        DrawKeyField(id, ref settings, stacked ? Layout.Scaled(160f) : InlineFieldWidth);
        if (stacked && settings.Key is { } key && key.Trim().Length > 0 && !RestraintKey.IsValidPassword(key))
            Status.Line(StatusKind.Caution, $"钥匙长度应为 {RestraintKey.MinLength} 至 {RestraintKey.MaxLength} 个字符，当前钥匙不会发送。");

        if (!struggle)
            return settings != before;
        if (stacked)
            StackedLabel("挣扎", labelWidth);
        DrawStruggleFields(id, ref settings, stacked ? FirstThenSameLine() : Layout.ContinueRowOrWrap, stacked ? "每次失败增加的分钟数" : null);
        return settings != before;
    }

    private static void StackedLabel(string text, float width)
    {
        var x = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(text);
        ImGui.SameLine();
        ImGui.SetCursorPosX(x + width);
    }

    /// The first control stays where the label left the cursor; the rest follow on the same line.
    private static Action<float> FirstThenSameLine()
    {
        var first = true;
        return _ =>
        {
            if (first)
                first = false;
            else
                ImGui.SameLine();
        };
    }

    private static void DrawKeyField(string id, ref LockSettings settings, float width)
    {
        var key = settings.Key ?? "";
        ImGui.SetNextItemWidth(width);
        if (ImGui.InputTextWithHint($"##ownerKeyInline_{id}", "钥匙（可选）", ref key, RestraintKey.MaxLength))
            settings.Key = key.Trim().Length == 0 ? null : key;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(settings.Key is { } k && !RestraintKey.IsValidPassword(k) ? $"过短，不会发送。{KeyHelpText}" : KeyHelpText);
    }

    /// `place` positions each control before it's drawn; `penaltyUnit` labels the penalty field when given.
    private static void DrawStruggleFields(string id, ref LockSettings settings, Action<float> place, string? penaltyUnit)
    {
        var level = (int)settings.Struggle;
        place(InlineFieldWidth);
        ImGui.SetNextItemWidth(InlineFieldWidth);
        if (ImGui.Combo($"##ownerStruggleInline_{id}", ref level, RestraintStruggle.LevelNames, RestraintStruggle.LevelNames.Length))
            settings.Struggle = (StruggleLevel)level;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(settings.Struggle == StruggleLevel.None ? StruggleHelpText
                : RestraintStruggle.Describe(new StruggleSetting(settings.Struggle, settings.PenaltyMinutes)));
        if (settings.Struggle == StruggleLevel.None || settings.Seconds is null)
            return;
        var penalty = settings.PenaltyMinutes;
        place(InlineFieldWidth);
        ImGui.SetNextItemWidth(InlineFieldWidth);
        if (ImGui.InputInt($"##ownerStrugglePenalty_{id}", ref penalty, 1, 5))
            settings.PenaltyMinutes = Math.Clamp(penalty, 0, RestraintStruggle.MaxPenaltyMinutes);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("每次挣扎失败增加的分钟数，0 表示不增加。");
        if (penaltyUnit is null)
            return;
        ImGui.SameLine();
        ImGui.TextDisabled(penaltyUnit);
    }

    private static void DrawMode(string id, ref LockSettings settings, LockKind kind, Action<float> place)
    {
        var gesture = kind == LockKind.Gesture;
        var names = kind switch
        {
            LockKind.Gesture => GestureModeNames,
            LockKind.OwnerLock => OwnerLockModeNames,
            LockKind.Outfit => OutfitModeNames,
            _ => ModeNames,
        };
        var timedMode = names.Length - 1;
        var mode = settings.Seconds is not null ? timedMode : kind == LockKind.Outfit && !settings.NotLocked ? 1 : 0;
        var comboWidth = ModeComboWidth(names);
        place(comboWidth);
        ImGui.SetNextItemWidth(comboWidth);
        if (ImGui.Combo($"##ownerLockInline_{id}", ref mode, names, names.Length))
        {
            if (mode == timedMode)
                settings.Seconds ??= gesture ? DefaultHoldSeconds : DefaultTimedMinutes * 60;
            else
            {
                settings.Seconds = null;
                if (kind == LockKind.Outfit)
                    settings.NotLocked = mode == 0;
            }
        }
        TutorialService.Anchor(TutorialAnchors.QuickLock);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(kind switch
            {
                LockKind.Gesture => GestureHelpText,
                LockKind.OwnerLock => OwnerLockHelpText,
                LockKind.Outfit => OutfitHelpText,
                _ => HelpText,
            });

        if (settings.Seconds is not { } seconds)
            return;
        if (gesture)
        {
            var hold = ClampHold(seconds);
            place(InlineFieldWidth);
            ImGui.SetNextItemWidth(InlineFieldWidth);
            if (ImGui.InputInt($"##ownerHoldInlineSeconds_{id}", ref hold, 5, 30))
                settings.Seconds = ClampHold(hold);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"秒（{TimeText.Duration(ClampHold(settings.Seconds.Value))}）");
            ImGui.SameLine();
            ImGui.TextDisabled("秒");
            return;
        }
        var minutes = Math.Max(1, seconds / 60);
        place(InlineFieldWidth);
        ImGui.SetNextItemWidth(InlineFieldWidth);
        if (ImGui.InputInt($"##ownerLockInlineMinutes_{id}", ref minutes, 15, 60))
            settings.Seconds = Math.Clamp(minutes, (int)RestraintLock.MinDuration.TotalMinutes, (int)RestraintLock.MaxDuration.TotalMinutes) * 60;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"分钟（{TimeText.Duration(settings.Seconds.Value)}）");
        ImGui.SameLine();
        ImGui.TextDisabled("分钟");
    }
}
