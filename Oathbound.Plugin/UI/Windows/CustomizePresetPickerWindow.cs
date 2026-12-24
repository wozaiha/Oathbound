using System;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Ipc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

/// A flat list of the Sub's own Customize+ profiles; they aren't shared, so there's no Owner mode.
public sealed class CustomizePresetPickerWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private string search = "";
    private Action<CustomizePlusProfile>? onSelected;

    public CustomizePresetPickerWindow(Plugin plugin) : base("选择 Customize+ 预设###CollarCustomizePresetPicker")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse;
        Size = new Vector2(420, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 240), MaximumSize = new Vector2(700, 800) };
    }

    public void Open(Action<CustomizePlusProfile> selected)
    {
        onSelected = selected;
        IsOpen = true;
    }

    public void Dispose() { }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        IconGlyph.Text(FontAwesomeIcon.UserEdit, "Customize+ 配置");
        ImGui.SameLine();
        IconGlyph.WrappedDisabled("口塞规则生效期间应用到你自己的角色。");
        using var card = Card.Begin("customizePresetPickerCard");

        var result = plugin.CustomizePlusIpc.GetOwnProfiles();
        if (result.Status == CustomizePlusScanStatus.Unavailable)
        {
            Status.Line(StatusKind.Error, "Customize+ 未安装或未就绪。");
            return;
        }
        if (result.Status == CustomizePlusScanStatus.Failed)
        {
            Status.Line(StatusKind.Error, $"无法读取 Customize+ 配置：{result.Error}");
            return;
        }
        if (result.Profiles.Count == 0)
        {
            IconGlyph.WrappedDisabled("未找到 Customize+ 配置，请先在 Customize+ 中创建。");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##customizePresetPickerSearch", "搜索配置…", ref search, 128);

        var filter = search.Trim();
        var visible = result.Profiles
            .Where(p => filter.Length == 0 || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        IconGlyph.WrappedDisabled($"显示 {visible.Count} / 共 {result.Profiles.Count} 个配置");
        ImGui.Separator();
        if (visible.Count == 0) { IconGlyph.WrappedDisabled("未找到匹配的配置。"); return; }

        foreach (var profile in visible)
        {
            if (ImGui.Button($"选择##customizePresetChoose_{profile.UniqueId}"))
            {
                onSelected?.Invoke(profile);
                IsOpen = false;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(profile.Name);
        }
    }
}
