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
    private string newTitleAlias = "";
    private string newTitleText = "";
    private bool newTitleIsPrefix;

    private Vector3 newTitleColor = new(1, 1, 1);
    private bool newTitleHasGlow;

    private Vector3 newTitleGlow = new(1, 1, 1);

    private string newTitleQuickText = "";
    private bool newTitleQuickIsPrefix;

    private Vector3 newTitleQuickColor = new(1, 1, 1);
    private bool newTitleQuickHasGlow;

    private Vector3 newTitleQuickGlow = new(1, 1, 1);

    private readonly ListDetail titleList = new();
    private const string NewTitleKey = "new:title";

    private void DrawTitleModule()
    {
        var config = plugin.Configuration;
        DrawFixedWordRow("titleFixed", new FixedWordInfo("清除称号", ControlWords.ClearTitle,
            "移除当前称号。此指令固定，不能重命名。"));

        var titles = config.Aliases.Titles;
        var items = titles.Select((t, i) => new ListDetailItem($"title:{i}", t.Alias, t.IsPrefix ? "前缀" : null, Tooltip: t.Text)).ToList();
        if (titleList.Selected == NewTitleKey)
            items.Add(new ListDetailItem(NewTitleKey, "新建称号别名"));

        using (Section.Begin("titleAliases", "你的称号别名"))
        {
            titleList.Draw("titles", items, () =>
                {
                    if (!ImGui.Button("+ 新建##titleAlias"))
                        return;
                    newTitleAlias = "";
                    newTitleText = "";
                    titleList.Select(NewTitleKey);
                },
                item => DrawTitleAliasDetail(config, titles, item),
                () => titleList.Selected == NewTitleKey && (newTitleAlias.Trim().Length > 0 || newTitleText.Trim().Length > 0),
                null, "暂无称号别名，点击「+ 新建」添加。");
        }
    }

    /// How a title reads next to a name, in its own colour.
    private static void DrawTitlePreview(string text, bool isPrefix, Vector3 color)
    {
        ImGui.TextDisabled("预览：");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(color, 1f), isPrefix ? $"«{text}»" : "你的名字");
        ImGui.SameLine();
        ImGui.TextColored(isPrefix ? Theme.TextMuted : new Vector4(color, 1f), isPrefix ? "你的名字" : $"«{text}»");
    }

    private void DrawTitleAliasDetail(PluginConfig config, List<TitleAliasDefinition> titles, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择称号别名或点击「+ 新建」。");
            return;
        }
        if (item.Key == NewTitleKey)
        {
            DrawTitleAddForm(config, titles);
            return;
        }
        if (!int.TryParse(item.Key["title:".Length..], out var index) || index >= titles.Count)
            return;

        var t = titles[index];
        ImGui.PushID($"titleAlias_{index}");
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.AccentHover, t.Alias);
        ImGui.SameLine();
        if (ConfirmDelete.Button("delete", t.Alias))
        {
            titles.RemoveAt(index);
            config.Save();
            titleList.Deleted();
            ImGui.PopID();
            return;
        }
        DrawTitlePreview(t.Text, t.IsPrefix, t.Color);

        if (DrawDeferredTextInput("别名##titleEdit", (t, "alias"), t.Alias, 32, out var alias) && alias.Trim().Length > 0 && !IsReserved(alias))
        {
            t.Alias = alias.Trim();
            config.Save();
        }
        IconGlyph.HelpMarker("主人发送此短语即可应用称号。");
        if (DrawDeferredTextInput("称号文本##titleEdit", (t, "text"), t.Text, 64, out var text) && text.Trim().Length > 0)
        {
            t.Text = text.Trim();
            config.Save();
        }
        var isPrefix = t.IsPrefix;
        if (ImGui.Checkbox("前缀（显示在名字前）##titleEdit", ref isPrefix))
        {
            t.IsPrefix = isPrefix;
            config.Save();
        }
        var color = t.Color;
        if (ImGui.ColorEdit3("颜色##titleEdit", ref color))
        {
            t.Color = color;
            config.Save();
        }
        var hasGlow = t.Glow is not null;
        var glow = t.Glow ?? new Vector3(1, 1, 1);
        var glowBefore = (hasGlow, glow);
        DrawGlowPicker("titleEdit", ref hasGlow, ref glow);
        if ((hasGlow, glow) != glowBefore)
        {
            t.Glow = hasGlow ? glow : null;
            config.Save();
        }
        ImGui.PopID();
    }

    private void DrawTitleAddForm(PluginConfig config, List<TitleAliasDefinition> titles)
    {
        using var box = Section.Begin("titleAdd", "添加称号别名");
        ImGui.InputText("别名##newTitle", ref newTitleAlias, 32);
        IconGlyph.HelpMarker("主人发送此短语即可应用称号，例如「goodgirl」。");
        ImGui.InputText("称号文本##newTitle", ref newTitleText, 64);
        IconGlyph.HelpMarker("通过 Honorific 应用的完整称号文本。");
        ImGui.Checkbox("前缀（显示在名字前）##newTitle", ref newTitleIsPrefix);
        IconGlyph.HelpMarker("在你的名字前显示称号。");
        ImGui.ColorEdit3("颜色##newTitle", ref newTitleColor);
        IconGlyph.HelpMarker("Honorific 称号颜色。");
        DrawGlowPicker("newTitle", ref newTitleHasGlow, ref newTitleGlow);
        if (newTitleText.Trim().Length > 0)
            DrawTitlePreview(newTitleText.Trim(), newTitleIsPrefix, newTitleColor);
        DrawReservedWordWarning(newTitleAlias);
        if (ImGui.Button("添加称号别名") && newTitleAlias.Trim().Length > 0 && newTitleText.Trim().Length > 0 && !IsReserved(newTitleAlias))
        {
            titles.Add(new TitleAliasDefinition { Alias = newTitleAlias.Trim(), Text = newTitleText.Trim(), IsPrefix = newTitleIsPrefix, Color = newTitleColor, Glow = newTitleHasGlow ? newTitleGlow : null });
            config.Save();
            newTitleAlias = "";
            newTitleText = "";
            titleList.Select($"title:{titles.Count - 1}");
        }
    }

    private void DrawTitleQuickSection(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Titles;
        DrawCommandRow("titleQuickFixed", canSend, new RowCommand("清除称号", "title clear", FixedActionIds.ClearTitle, "移除服从者的称号。"));

        using (Section.Begin("titleQuickSaved", "已保存的称号"))
        {
            DrawSavedQuickListDetail("titleQuick", quick, canSend, cmd => new ListDetailItem("", cmd.Label, cmd.TitleIsPrefix ? "前缀" : null),
                "暂无已保存的称号，点击「+ 新建」添加。", "新建称号", () => DrawTitleQuickAddForm(quick), () => newTitleQuickText.Trim().Length > 0,
                cmd =>
                {
                    if (cmd.Command.StartsWith("title style ", StringComparison.OrdinalIgnoreCase)
                        && TitleCommand.TryParseStyleCommand(cmd.Command["title style ".Length..], out var text, out var prefix, out var color, out _))
                        DrawTitlePreview(text, prefix, color);
                });
        }
    }

    private int? newTitleQuickLock;

    private void DrawTitleQuickAddForm(List<QuickCommand> quick)
    {
        using var addBox = Section.Begin("titleQuickAdd", "添加称号命令");
        ItemWidth(220);
        ImGui.InputText("##newQuickTitle", ref newTitleQuickText, 64);
        IconGlyph.HelpMarker("通过 Honorific 应用的完整称号文本。");
        ImGui.Checkbox("前缀（显示在名字前）##newQuickTitle", ref newTitleQuickIsPrefix);
        IconGlyph.HelpMarker("将称号显示在服从者名字前。");
        ImGui.ColorEdit3("颜色##newQuickTitle", ref newTitleQuickColor);
        IconGlyph.HelpMarker("Honorific 称号颜色，与服从者的称号别名选色器一致。");
        DrawGlowPicker("newQuickTitle", ref newTitleQuickHasGlow, ref newTitleQuickGlow);
        var lockSettings = new LockSettings(newTitleQuickLock);
        if (OwnerLockOption.Draw("newQuickTitle", ref lockSettings, LockKind.OwnerLock, LockLayout.Stacked))
            newTitleQuickLock = lockSettings.Seconds;
        if (newTitleQuickText.Trim().Length > 0)
            DrawTitlePreview(newTitleQuickText.Trim(), newTitleQuickIsPrefix, newTitleQuickColor);
        if (ImGui.Button("保存称号##quickTitle") && newTitleQuickText.Trim().Length > 0)
        {
            var text = newTitleQuickText.Trim();
            var glow = newTitleQuickHasGlow ? newTitleQuickGlow : (Vector3?)null;
            quick.Add(new QuickCommand
            {
                Label = text,
                Command = TitleCommand.BuildStyleCommand(text, newTitleQuickIsPrefix, newTitleQuickColor, glow),
                TitleIsPrefix = newTitleQuickIsPrefix,
                TitleColor = newTitleQuickColor,
                TitleGlow = glow,
                LockSeconds = newTitleQuickLock,
            });
            plugin.Configuration.Save();
            newTitleQuickText = "";
            newTitleQuickLock = null;
            newTitleQuickIsPrefix = false;
            newTitleQuickColor = new Vector3(1, 1, 1);
            newTitleQuickHasGlow = false;
            newTitleQuickGlow = new Vector3(1, 1, 1);
            QuickList("titleQuick").Select($"titleQuick:{quick.Count - 1}");
        }
        IconGlyph.HelpMarker("保存并锁定称号，直到你清除或定时结束。期间服从者自己的称号无法覆盖它。");
    }
}
