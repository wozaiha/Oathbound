using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// Owner-side picker for the `moodle:"..."` option, choosing from the Sub's imported moodle commands.
/// "Sub's default" (null) sends the command unchanged.
public static class OwnerMoodleOverride
{
    private const string MoodleApplyPrefix = "moodle apply ";

    /// Every Owner send surface goes through this, so a moodle travels only with the command it was picked for.
    /// The fixed `leash` also carries the duty pause and saved length, before the moodle.
    public static string ForSend(PluginConfig config, string command, string? commandMoodle)
    {
        if (!command.Trim().Equals(ControlWords.Leash, StringComparison.OrdinalIgnoreCase))
            return Apply(command, commandMoodle);
        var leash = config.QuickCommands.PauseLeashInDuties ? DutyPauseOption.Append(command.Trim()) : command.Trim();
        var withLength = LengthOption.Append(leash, config.QuickCommands.LeashLengthYalms);
        return MoodleOption.Append(withLength, commandMoodle ?? config.QuickCommands.LeashMoodleOverride);
    }

    /// Also where its struggle setting and lock timer are added.
    public static string ForSend(PluginConfig config, QuickCommand cmd) =>
        OwnerLockOption.Apply(ForSend(config, RestraintStruggle.Insert(cmd.Command, cmd.StruggleSetting), cmd.MoodleOverride), cmd.LockSeconds, cmd.LockKey);

    /// Uses the timer snapshotted when favorited.
    public static string ForFavoriteSend(PluginConfig config, QuickCommand cmd) =>
        OwnerLockOption.Apply(ForSend(config, RestraintStruggle.Insert(cmd.Command, cmd.StruggleSetting), cmd.MoodleOverride), cmd.FavoriteLockSeconds, cmd.FavoriteLockKey);

    public static IReadOnlyList<(string Label, string Selector)> Choices(PluginConfig config) =>
        config.QuickCommands.Moodles
            .Select(c => c.Command.StartsWith(MoodleApplyPrefix, StringComparison.OrdinalIgnoreCase)
                         && CommandSelector.TryRead(c.Command[MoodleApplyPrefix.Length..], out var selector, out _)
                         && !selector.Contains('"')
                ? (Label: MoodlesTextFormat.StripMarkup(c.Label), Selector: selector)
                : (Label: "", Selector: ""))
            .Where(c => c.Selector.Length > 0)
            .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool Accepts(string command)
    {
        var trimmed = command.Trim();
        return trimmed.Equals(ControlWords.Leash, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("outfit lock ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("outfit wear ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("restraint lock ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("restraint catalog ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("restraint wear ", StringComparison.OrdinalIgnoreCase);
    }

    public static string Apply(string command, string? chosen) =>
        chosen is not null && Accepts(command) ? MoodleOption.Append(command, chosen) : command;

    /// `chosen` stays null for "Sub's default".
    /// `bare` drops the label and help for a caller that lays them out itself and sets the width.
    public static void Draw(string id, PluginConfig config, ref string? chosen, bool bare = false)
    {
        var choices = Choices(config);
        var current = chosen;
        var preview = current is null
            ? "服从者默认值"
            : choices.Where(c => c.Selector == current).Select(c => c.Label).FirstOrDefault() ?? current;
        if (!bare)
            Layout.ItemWidth(200);
        if (ImGui.BeginCombo($"{(bare ? "" : "状态效果")}##ownerMoodle_{id}", preview))
        {
            if (ImGui.Selectable($"服从者默认值##ownerMoodle_{id}", chosen is null))
                chosen = null;
            if (choices.Count == 0)
                ImGui.TextDisabled("尚未从服从者导入 Moodles 状态（同步页）。");
            foreach (var (label, selector) in choices)
            {
                if (ImGui.Selectable($"{label}##ownerMoodle_{id}_{selector}", chosen == selector))
                    chosen = selector;
            }
            ImGui.EndCombo();
        }
        if (!bare)
            IconGlyph.HelpMarker("选择随此项施加的状态。「服从者默认值」使用对方自己的选择。");
    }
}
