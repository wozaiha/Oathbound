using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private string newGestureAlias = "";

    private string gestureModSearch = "";

    private readonly ListDetail gestureList = new();

    private void DrawGestureModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("在同步模块中选择并扫描动画模组，然后选择动画查看详情并设置别名。");

        var held = plugin.GestureCommand.IsHeld;
        if (plugin.GestureCommand.HasActiveTemporary && !held)
        {
            using (ImRaii.Disabled(plugin.CageService.IsCaged))
            {
                if (ImGui.Button("重置当前动画"))
                    plugin.GestureCommand.ResetActiveTemporary();
            }
            IconGlyph.HelpMarker("立即还原动画模组的已保存设置，无需等待约 30 秒的空闲超时。");
        }

        var gestures = config.Aliases.Gestures;
        var catalog = config.GestureMapping.LocalCatalog.Values.Where(e => e.Trigger != null)
            .OrderBy(e => e.ModName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.GroupOrder).ThenBy(e => e.OptionOrder).ThenBy(e => e.TriggerOrder)
            .ToList();
        var items = catalog.GroupBy(e => e.ModDirectory).Select(mod =>
        {
            var withAlias = mod.Count(e => gestures.Any(g => g.GestureId == e.Id));
            return new ListDetailItem($"mod:{mod.Key}", mod.First().ModName, $"{mod.Count()}",
                Tooltip: $"共 {mod.Count()} 个动画，其中 {withAlias} 个有别名");
        }).ToList();
        // Aliases whose animation is gone from the latest scan, so they can still be found and deleted.
        var staleCount = gestures.Count(g => string.IsNullOrEmpty(g.GestureId) || !config.GestureMapping.LocalCatalog.ContainsKey(g.GestureId));
        if (staleCount > 0)
            items.Add(new ListDetailItem(StaleGesturesKey, "扫描未找到", $"{staleCount}", Group: "需要重新扫描"));

        using (Section.Begin("gestureAliases", "你的动画"))
        {
            if (catalog.Count == 0)
                DrawGoToSyncTabPrompt("尚未扫描到动画。");
            gestureList.Draw("gestures", items, null, item => DrawGestureModDetail(config, gestures, catalog, item),
                () => newGestureAlias.Trim().Length > 0,
                _ =>
                {
                    newGestureAlias = "";
                    gestureAnimId = null;
                },
                "尚未扫描。");
        }
    }

    private const string StaleGesturesKey = "stale";
    private string? gestureAnimId;

    private void DrawGestureModDetail(PluginConfig config, List<GestureAliasDefinition> gestures, List<GestureCatalogEntry> catalog, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("请选择动画模组。");
            return;
        }

        if (item.Key == StaleGesturesKey)
        {
            Status.Line(StatusKind.Caution, "最新扫描未找到这些别名对应的动画。请重新扫描，或删除别名后重新创建。");
            foreach (var (stale, index) in gestures.Select((g, i) => (g, i)).ToList())
            {
                if (!string.IsNullOrEmpty(stale.GestureId) && config.GestureMapping.LocalCatalog.ContainsKey(stale.GestureId))
                    continue;
                ImGui.PushID($"staleGesture_{index}");
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.AccentHover, stale.Alias);
                ImGui.SameLine();
                ImGui.TextDisabled($"{(stale.AnimationName.Length > 0 ? stale.AnimationName : stale.EmoteName)} ({stale.ModName})");
                ContinueRowOrWrap(ButtonWidth("删除"));
                if (ConfirmDelete.Button("delete", stale.Alias))
                {
                    gestures.RemoveAt(index);
                    config.Save();
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }
            return;
        }

        var anims = catalog.Where(e => $"mod:{e.ModDirectory}" == item.Key).ToList();
        if (anims.Count == 0)
            return;
        var selected = anims.FirstOrDefault(e => e.Id == gestureAnimId) ?? anims[0];
        ImGui.TextColored(Theme.AccentHover, anims[0].ModName);
        ImGui.TextDisabled($"{anims.Count} 个动画");

        Section.SubHeading("动画");
        DrawAnimationPicker(anims, selected.Id, e => gestures.Where(g => g.GestureId == e.Id).Select(g => g.Alias), e => e.GroupName,
            e => $"{e.AnimationName} - {e.Trigger!.Label}", e => e.Id, id =>
            {
                gestureAnimId = id;
                newGestureAlias = "";
            });

        DrawGestureDetail(config, gestures, selected);
    }

    private void DrawGestureDetail(PluginConfig config, List<GestureAliasDefinition> gestures, GestureCatalogEntry entry)
    {
        if (entry.Trigger is null)
            return;
        ImGui.PushID($"gesture_{entry.Id}");
        ImGui.Spacing();
        ImGui.TextColored(Theme.AccentHover, entry.AnimationName);
        if (entry.GroupName.Length > 0)
            ImGui.TextDisabled(entry.GroupName);
        if (entry.Unplayable is { } why)
            Status.Line(StatusKind.Caution, $"无法播放或分享：{why}");
        ImGui.TextUnformatted($"播放：{entry.Trigger.DisplayName}");
        if (entry.Trigger.Label != entry.Trigger.DisplayName)
            ImGui.TextDisabled(entry.Trigger.Label);
        if (entry.GroupSelections.Count > 0)
        {
            Section.SubHeading("启用的模组选项");
            foreach (var (group, options) in entry.GroupSelections)
                IconGlyph.WrappedDisabled($"{group}: {string.Join(", ", options)}");
        }

        Section.SubHeading("别名");
        var bound = gestures.Select((g, i) => (g, i)).Where(x => x.g.GestureId == entry.Id).ToList();
        if (bound.Count == 0)
            IconGlyph.WrappedDisabled("尚无播放此动画的别名。");
        foreach (var (alias, index) in bound)
        {
            ImGui.PushID($"gestureAlias_{index}");
            if (DrawDeferredTextInput("##aliasEdit", (alias, "alias"), alias.Alias, 32, out var renamed) && renamed.Trim().Length > 0 && !IsReserved(renamed))
            {
                alias.Alias = renamed.Trim();
                config.Save();
            }
            ImGui.SameLine();
            if (ConfirmDelete.Button("delete", alias.Alias))
            {
                gestures.RemoveAt(index);
                config.Save();
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        Section.SubHeading("添加别名");
        ItemWidth(160);
        ImGui.InputTextWithHint("##newGesture", "别名", ref newGestureAlias, 32);
        IconGlyph.HelpMarker("主人发送此短语即可播放动画。");
        DrawReservedWordWarning(newGestureAlias);
        using (ImRaii.Disabled(newGestureAlias.Trim().Length == 0 || IsReserved(newGestureAlias)))
        {
            if (ImGui.Button("添加别名##newGesture"))
            {
                gestures.Add(new GestureAliasDefinition
                {
                    Alias = newGestureAlias.Trim(),
                    GestureId = entry.Id,
                    AnimationName = entry.AnimationName,
                    ModDirectory = entry.ModDirectory,
                    ModName = entry.ModName,
                    EmoteName = entry.Trigger.DisplayName.TrimStart('/'),
                });
                config.Save();
                newGestureAlias = "";
            }
        }
        ImGui.PopID();
    }

    private void DrawGestureQuickSection(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Gestures;
        // No Clear imported here: wiping the imported list was too easy to hit while trying to stop an animation.

        // Drawn even with nothing imported - the Sub may be held by an alias or a Custom Trigger.
        DrawCommandRow("gestureQuickFixed", canSend, new RowCommand("停止动画", $"gesture {CommandComposer.StopGestureWord}", FixedActionIds.StopAnimation,
            "发送动画后，服从者会被固定在原地。停止后即可恢复移动。"));

        if (quick.Count == 0)
        {
            DrawGoToSyncTabPrompt("尚未导入动画。");
            return;
        }

        // Manifest order within a mod, not alphabetical - "10" would sort before "2". Sorting the saved list itself
        // keeps the list keys (positions) matching what's shown.
        var ordered = quick.OrderBy(c => c.GestureModName ?? "￿", StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.GestureGroupOrder).ThenBy(c => c.GestureOptionOrder).ToList();
        if (!ordered.SequenceEqual(quick))
        {
            quick.Clear();
            quick.AddRange(ordered);
        }

        using var _ = Section.Begin("gestureQuickList", "服从者的动画");
        static string ModOf(QuickCommand c) => c.GestureModName ?? "其他";
        var items = ListGroups.Finish(quick.GroupBy(ModOf).Select(mod => new ListDetailItem($"mod:{mod.Key}", mod.Key, $"{mod.Count()}",
            Tooltip: $"{mod.Count()} 个动画",
            Group: mod.All(c => c.Source == ImportSource.Imported) ? ListGroups.FromSub : ListGroups.WrittenByYou)));
        var listDetail = QuickList("gestureQuick");
        listDetail.Draw("gestureQuick", items, null, item =>
            {
                if (item is null)
                {
                    IconGlyph.WrappedDisabled("请选择动画模组。");
                    return;
                }
                var anims = quick.Where(c => $"mod:{ModOf(c)}" == item.Key).ToList();
                if (anims.Count == 0)
                    return;
                var selected = ownerGestureAnim is { } current && anims.Contains(current) ? current : anims[0];
                ownerGestureAnim = selected;
                ImGui.TextColored(Theme.AccentHover, item.Label);
                ImGui.TextDisabled($"{anims.Count} 个动画");

                Section.SubHeading("动画");
                // Switching would drop an unsaved edit, so the others wait until it's saved or cancelled.
                var dirty = QuickEditDirty(selected);
                DrawAnimationPicker(anims, quick.IndexOf(selected).ToString(), _ => [], c => c.GestureGroupName,
                    c => AutoLabeledGesture(plugin.Configuration, c) is { } entry ? $"{entry.AnimationName} - {entry.Trigger!.Label}" : c.Label,
                    c => quick.IndexOf(c).ToString(),
                    id =>
                    {
                        CancelQuickCommandEdit();
                        ownerGestureAnim = quick[int.Parse(id)];
                    },
                    c => dirty && !ReferenceEquals(c, selected));

                ImGui.Spacing();
                DrawSavedQuickDetail(selected, quick, canSend, listDetail, cmd =>
                {
                    if (cmd.GestureGroupName is { Length: > 0 } group)
                        ImGui.TextDisabled(group);
                    if (AutoLabeledGesture(plugin.Configuration, cmd) is { Trigger: { } trigger })
                        ImGui.TextUnformatted($"播放：{trigger.Label}");
                });
            },
            () => ownerGestureAnim is { } c && QuickEditDirty(c),
            _ =>
            {
                CancelQuickCommandEdit();
                ownerGestureAnim = null;
            },
            "尚未导入动画。");
    }

    private QuickCommand? ownerGestureAnim;

    /// Null for manual or renamed entries. Also used by SubControlWindow.
    internal static GestureExportEntry? AutoLabeledGesture(PluginConfig config, QuickCommand cmd) =>
        cmd.Target is { } target &&
        config.PeerGestureCatalog.TryGetValue(target, out var entry) &&
        entry.Trigger is not null && cmd.Label == entry.DisplayLabel
            ? entry
            : null;
}
