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
    private string newMoodleAlias = "";

    private readonly ListDetail moodleList = new();

    private void DrawMoodlesModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("在「同步」模块扫描自己注册的 Moodles 状态，然后选择一个设置别名。");
        DrawFixedWordRow("moodleFixed", new FixedWordInfo("清除状态", ControlWords.ClearMoodle,
            "清除 Moodles 状态，仍在生效的项目所附带的状态除外。此指令不能重命名。"));

        var moodleAliases = config.Aliases.Moodles;
        var statuses = config.MoodlesMapping.LocalCatalog.Values.OrderBy(s => MoodlesTextFormat.StripMarkup(s.Name), StringComparer.OrdinalIgnoreCase).ToList();
        var items = statuses.Select(st =>
        {
            var aliases = moodleAliases.Where(m => m.StatusId == st.StatusId).Select(m => m.Alias).ToList();
            return new ListDetailItem($"status:{st.StatusId}", MoodlesTextFormat.StripMarkup(st.Name), aliases.Count > 0 ? string.Join(", ", aliases) : null);
        }).ToList();
        items.AddRange(moodleAliases.Select((m, i) => (m, i))
            .Where(x => string.IsNullOrEmpty(x.m.StatusId) || !config.MoodlesMapping.LocalCatalog.ContainsKey(x.m.StatusId))
            .Select(x => new ListDetailItem($"stale:{x.i}", x.m.Alias, "需重新扫描", Group: "需要重新扫描")));

        using (Section.Begin("moodleAliases", "你的状态效果"))
        {
            if (statuses.Count == 0)
                DrawGoToSyncTabPrompt("尚未扫描到 Moodles 状态。");
            moodleList.Draw("moodles", items, null, item => DrawMoodleStatusDetail(config, moodleAliases, item),
                () => newMoodleAlias.Trim().Length > 0, _ => newMoodleAlias = "",
                "尚未扫描。");
        }
    }

    private void DrawMoodleStatusDetail(PluginConfig config, List<MoodlesAliasDefinition> moodleAliases, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("请选择状态。");
            return;
        }
        if (item.Key.StartsWith("stale:") && int.TryParse(item.Key["stale:".Length..], out var staleIndex) && staleIndex < moodleAliases.Count)
        {
            var stale = moodleAliases[staleIndex];
            ImGui.TextColored(Theme.AccentHover, stale.Alias);
            Status.Line(StatusKind.Caution, $"最新扫描中没有 {MoodlesTextFormat.StripMarkup(stale.StatusName)}。请重新扫描，或删除别名后重建。");
            if (ConfirmDelete.Button("deleteStaleMoodle", stale.Alias))
            {
                moodleAliases.RemoveAt(staleIndex);
                config.Save();
                moodleList.Deleted();
            }
            return;
        }
        if (!config.MoodlesMapping.LocalCatalog.TryGetValue(item.Key["status:".Length..], out var status))
            return;

        ImGui.PushID($"moodleStatus_{status.StatusId}");
        ImGui.TextColored(Theme.AccentHover, MoodlesTextFormat.StripMarkup(status.Name));

        Section.SubHeading("别名");
        var bound = moodleAliases.Select((m, i) => (m, i)).Where(x => x.m.StatusId == status.StatusId).ToList();
        if (bound.Count == 0)
            IconGlyph.WrappedDisabled("此状态尚无别名。");
        foreach (var (alias, index) in bound)
        {
            ImGui.PushID($"moodleAlias_{index}");
            if (DrawDeferredTextInput("##aliasEdit", (alias, "alias"), alias.Alias, 32, out var renamed) && renamed.Trim().Length > 0 && !IsReserved(renamed))
            {
                alias.Alias = renamed.Trim();
                config.Save();
            }
            ImGui.SameLine();
            if (ConfirmDelete.Button("delete", alias.Alias))
            {
                moodleAliases.RemoveAt(index);
                config.Save();
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        Section.SubHeading("添加别名");
        ItemWidth(160);
        ImGui.InputTextWithHint("##newMoodle", "别名", ref newMoodleAlias, 32);
        IconGlyph.HelpMarker("主人发送此短语即可应用状态。开启 Moodles 权限后立即生效。");
        DrawReservedWordWarning(newMoodleAlias);
        using (ImRaii.Disabled(newMoodleAlias.Trim().Length == 0 || IsReserved(newMoodleAlias)))
        {
            if (ImGui.Button("添加别名##newMoodle"))
            {
                moodleAliases.Add(new MoodlesAliasDefinition { Alias = newMoodleAlias.Trim(), StatusId = status.StatusId, StatusName = status.Name });
                config.Save();
                newMoodleAlias = "";
            }
        }
        ImGui.PopID();
    }

    private readonly ListDetail ownerMoodleList = new();
    private const string NewOwnMoodleKey = "own:new";

    private void DrawMoodlesQuickSection(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Moodles;
        var own = plugin.Configuration.QuickCommands.CustomMoodles;
        DrawCommandRow("moodlesQuickFixed", canSend, new RowCommand("清除状态", "moodle clear", FixedActionIds.ClearMoodle,
            "清除服从者的状态效果，仍在生效的项目附带的状态除外。"));
        if (quick.Count == 0)
            DrawGoToSyncTabPrompt("尚未导入 Moodles 状态。");

        var rows = quick.Select((c, i) => new ListDetailItem($"sub:{i}", MoodlesTextFormat.StripMarkup(c.Label), Group: ListGroups.Of(c))).ToList();
        rows.AddRange(own.Select((c, i) => new ListDetailItem($"own:{i}", c.Label, Group: ListGroups.WrittenByYou,
            Tooltip: c.CustomMoodle?.Description is { Length: > 0 } description ? description : null)));
        if (ownerMoodleList.Selected == NewOwnMoodleKey)
            rows.Add(new ListDetailItem(NewOwnMoodleKey, "新建状态", Group: ListGroups.WrittenByYou));
        var items = ListGroups.Finish(rows);

        QuickCommand? FindSub(string? key) => key is not null && key.StartsWith("sub:") && int.TryParse(key[4..], out var i) && i < quick.Count ? quick[i] : null;
        QuickCommand? FindOwn(string? key) => key is not null && key != NewOwnMoodleKey && key.StartsWith("own:") && int.TryParse(key[4..], out var i) && i < own.Count ? own[i] : null;

        using var section = Section.Begin("customMoodles", "Moodles");
        IconGlyph.WrappedDisabled("包括服从者的状态及你编写的状态。使用后者需对方开启「允许主人自定义状态效果」。");
        ownerMoodleList.Draw("ownerMoodles", items,
            () =>
            {
                if (!ImGui.Button("+ 新建状态"))
                    return;
                CancelQuickCommandEdit();
                ResetCustomMoodleBuilder();
                ownerMoodleList.Select(NewOwnMoodleKey);
            },
            item =>
            {
                if (item is null)
                {
                    IconGlyph.WrappedDisabled("选择状态，或点击「+ 新建状态」自行编写。");
                    return;
                }
                if (item.Key == NewOwnMoodleKey)
                {
                    var before = own.Count;
                    using (Section.Begin("customMoodleBuilder", "编写状态"))
                        DrawCustomMoodleBuilder(own);
                    if (own.Count > before)
                        ownerMoodleList.Select($"own:{own.Count - 1}");
                    return;
                }
                if (FindSub(item.Key) is { } subMoodle)
                    DrawSavedQuickDetail(subMoodle, quick, canSend, ownerMoodleList, null);
                else if (FindOwn(item.Key) is { } ownMoodle)
                    DrawOwnMoodleDetail(ownMoodle, own, canSend);
            },
            () => ownerMoodleList.Selected == NewOwnMoodleKey ? cmDraft.Title.Length > 0
                : FindSub(ownerMoodleList.Selected) is { } s ? QuickEditDirty(s)
                : FindOwn(ownerMoodleList.Selected) is { } o && ReferenceEquals(cmEditing, o) && cmDraft.ApplyCommand() != o.Command,
            item =>
            {
                CancelQuickCommandEdit();
                ResetCustomMoodleBuilder();
                if (FindSub(item?.Key) is { } subMoodle)
                    BeginQuickCommandEdit(subMoodle, quick);
            },
            "暂无状态。服从者同步目录后会显示其状态，也可点击「+ 新建状态」自行编写。");
    }

    private void DrawOwnMoodleDetail(QuickCommand cmd, List<QuickCommand> own, bool canSend)
    {
        if (cmd.CustomMoodle is not { } moodle)
            return;
        var id = moodle.Id.ToString("N");
        ImGui.PushID(id);
        DrawMoodleIcon((uint)moodle.IconId);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.AccentHover, cmd.Label);
        ContinueRowOrWrap(StarWidth);
        DrawFavoriteToggle(cmd, id);
        ContinueRowOrWrap(ButtonWidth("删除"));
        if (ConfirmDelete.Button("delete", cmd.Label))
        {
            own.Remove(cmd);
            ResetCustomMoodleBuilder();
            plugin.Configuration.Save();
            ownerMoodleList.Deleted();
            ImGui.EndGroup();
            ImGui.PopID();
            return;
        }
        if (moodle.Description.Length > 0)
            IconGlyph.WrappedDisabled(moodle.Description);
        ImGui.EndGroup();

        Section.SubHeading("发送");
        SendButton.Draw(plugin, new SendSpec(id, "发送") { Command = OwnerMoodleOverride.ForSend(plugin.Configuration, cmd), AnchorQuickSend = true });
        OwnerLockOption.DrawInline(id, cmd, plugin.Configuration);
        ContinueRowOrWrap(ButtonWidth("取下"));
        SendButton.Draw(plugin, new SendSpec(id + "_remove", "取下") { Command = moodle.RemoveCommand(), AnchorQuickSend = true });

        Section.SubHeading("编辑");
        // The builder's Save and Cancel end the edit; reopen it so the detail pane always shows it.
        if (!ReferenceEquals(cmEditing, cmd))
        {
            cmEditing = cmd;
            cmDraft = moodle.Clone();
        }
        using (Section.Begin("customMoodleBuilder"))
            DrawCustomMoodleBuilder(own);
        ImGui.PopID();
    }
}
