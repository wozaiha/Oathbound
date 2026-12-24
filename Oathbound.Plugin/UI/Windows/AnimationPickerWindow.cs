using System;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

/// Its own roomy window so mod/group/option names stay readable instead of squeezed into a combo.
public sealed class AnimationPickerWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private string search = "";
    private Action<GestureCatalogEntry>? onSelected;
    private Action<GestureExportEntry>? onImportedSelected;
    private bool importedMode;
    private bool includeTriggerless;

    public AnimationPickerWindow(Plugin plugin) : base("添加动画###CollarAnimationPicker")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse;
        Size = new Vector2(720, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 420), MaximumSize = new Vector2(1100, 1000) };
    }

    public void Open(Action<GestureCatalogEntry> selected)
    {
        importedMode = false;
        includeTriggerless = false;
        onSelected = selected;
        onImportedSelected = null;
        IsOpen = true;
    }

    public void OpenImported(Action<GestureExportEntry> selected)
    {
        importedMode = true;
        includeTriggerless = false;
        onImportedSelected = selected;
        onSelected = null;
        IsOpen = true;
    }

    public void OpenForRestraint(Action<GestureCatalogEntry> selected)
    {
        Open(selected);
        includeTriggerless = true;
    }

    public void OpenImportedForRestraint(Action<GestureExportEntry> selected)
    {
        OpenImported(selected);
        includeTriggerless = true;
    }

    public void Dispose() { }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        IconGlyph.Text(FontAwesomeIcon.TheaterMasks, "动画库");
        ImGui.SameLine();
        IconGlyph.WrappedDisabled("为此别名选择具体的命名选项和触发动作。");
        using var card = Card.Begin("animationPickerCard", noScroll: true);

        var buttonWidth = Layout.Scaled(82);
        ImGui.SetNextItemWidth(Math.Max(1f, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        ImGui.InputTextWithHint("##animationPickerSearch", "搜索模组、分组、动画、命令或姿势…", ref search, 128);
        ImGui.SameLine();
        if (ImGui.Button("重新扫描", new Vector2(buttonWidth, 0))) plugin.GestureCommand.Rescan();

        if (importedMode)
        {
            DrawImported();
            return;
        }

        var all = plugin.Configuration.GestureMapping.LocalCatalog.Values.Where(e => e.Unplayable is null).ToList();
        if (all.Count == 0)
        {
            Status.Line(StatusKind.Caution, "尚未扫描动画。请在同步模块中选择 Penumbra 模组并扫描，然后返回此处。");
            if (ImGui.Button("前往同步"))
                plugin.ModuleWindow.Show("sync");
            return;
        }

        var filter = search.Trim();
        var visible = all.Where(e => filter.Length == 0
            || e.ModName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.AnimationName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (e.Trigger?.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        IconGlyph.WrappedDisabled($"显示 {visible.Count} / 共发现 {all.Count} 项");
        ImGui.Separator();
        using var child = ImRaii.Child("animationPickerResults", Vector2.Zero, false);
        if (visible.Count == 0) { IconGlyph.WrappedDisabled("未找到匹配的动画。"); return; }

        foreach (var mod in visible.GroupBy(e => new { e.ModDirectory, e.ModName }).OrderBy(g => g.Key.ModName, StringComparer.OrdinalIgnoreCase))
        {
            var first = mod.First();
            var flags = filter.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
            if (!ImGui.CollapsingHeader($"{mod.Key.ModName}##pickerMod_{mod.Key.ModDirectory}", flags)) continue;
            ImGui.Indent();
            IconGlyph.WrappedDisabled(first.ModEnabled ? "已在 Penumbra 中启用" : "已在 Penumbra 中禁用，使用时临时启用");

            foreach (var group in mod.GroupBy(e => new { e.GroupName, e.GroupOrder }).OrderBy(g => g.Key.GroupOrder))
            {
                var groupOpen = group.Count() <= 4 || filter.Length > 0
                    ? ImGuiTreeNodeFlags.DefaultOpen
                    : ImGuiTreeNodeFlags.None;
                if (!ImGui.TreeNodeEx($"{group.Key.GroupName}##pickerGroup_{mod.Key.ModDirectory}_{group.Key.GroupOrder}", groupOpen)) continue;

                foreach (var option in group.GroupBy(e => new { e.AnimationName, e.OptionOrder }).OrderBy(g => g.Key.OptionOrder))
                {
                    ImGui.TextUnformatted(option.Key.AnimationName);
                    foreach (var entry in option.OrderBy(e => e.TriggerOrder))
                    {
                        ImGui.Indent();
                        if (entry.Trigger is null)
                        {
                            const string triggerlessLabel = "仅启用此 Penumbra 选项（待机 / 走路）";
                            if (includeTriggerless)
                            {
                                Layout.TextWithActions(triggerlessLabel, Layout.ActionsWidth("选择"), t => ImGui.TextDisabled(t));
                                if (ImGui.Button($"选择##pickerChoose_{entry.Id}"))
                                {
                                    onSelected?.Invoke(entry);
                                    IsOpen = false;
                                }
                            }
                            else
                            {
                                IconGlyph.WrappedDisabled(triggerlessLabel);
                            }
                        }
                        else
                        {
                            Layout.TextWithActions(entry.Trigger.Label, Layout.ActionsWidth("选择"), t => ImGui.TextColored(Theme.Accent, t));
                            if (ImGui.Button($"选择##pickerChoose_{entry.Id}"))
                            {
                                onSelected?.Invoke(entry);
                                IsOpen = false;
                            }
                        }
                        ImGui.Unindent();
                    }
                }
                ImGui.TreePop();
            }
            ImGui.Unindent();
        }
    }

    private void DrawImported()
    {
        var all = plugin.Configuration.PeerGestureCatalog.Values.ToList();
        if (all.Count == 0)
        {
            Status.Line(StatusKind.Caution, "尚未导入服从者的动画库。请先在主人控制面板导入对方的目录。");
            return;
        }
        var filter = search.Trim();
        var visible = all.Where(e => (includeTriggerless || e.Trigger is not null) && (filter.Length == 0 || e.ModName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase) || e.AnimationName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (e.Trigger?.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
        IconGlyph.WrappedDisabled($"显示 {visible.Count} / 从服从者导入 {all.Count} 项");
        ImGui.Separator();
        using var child = ImRaii.Child("importedAnimationPickerResults", Vector2.Zero, false);
        foreach (var mod in visible.GroupBy(e => e.ModName).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!ImGui.CollapsingHeader($"{mod.Key}##imported_{mod.Key}", filter.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) continue;
            foreach (var entry in mod.OrderBy(e => e.GroupOrder).ThenBy(e => e.OptionOrder))
            {
                if (ImGui.Button($"选择##importedChoose_{entry.Id}"))
                {
                    onImportedSelected?.Invoke(entry);
                    IsOpen = false;
                }
                ImGui.SameLine();
                var mode = entry.Trigger is null ? "仅启用选项" : entry.Trigger.Label;
                var optionName = entry.AnimationName.Length <= 64 ? entry.AnimationName : $"{entry.AnimationName[..61]}...";
                ImGui.TextWrapped($"{optionName} · {mode}");
                if (ImGui.IsItemHovered() && entry.AnimationName.Length > 64)
                    ImGui.SetTooltip(entry.DisplayLabel);
            }
        }
    }
}
