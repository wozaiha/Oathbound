using System;
using System.Numerics;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;

namespace Oathbound.Plugin.UI;

internal static class SafewordEditor
{
    public static void Draw(PluginConfig config, string id, ref bool reveal, string? help = null)
    {
        ImGui.PushID(id);
        var value = config.PanicSafeword ?? "";
        var revealWidth = ImGui.CalcTextSize(reveal ? "隐藏" : "显示").X + ImGui.GetStyle().FramePadding.X * 2f;
        ImGui.SetNextItemWidth(Math.Max(1f, ImGui.GetContentRegionAvail().X - revealWidth - ImGui.GetStyle().ItemSpacing.X));
        var flags = reveal ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password;
        if (ImGui.InputTextWithHint("##safeword", "安全词（可选）", ref value, 32, flags))
        {
            config.PanicSafeword = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            config.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button(reveal ? "隐藏" : "显示", new Vector2(revealWidth, 0)))
            reveal = !reveal;

        IconGlyph.WrappedColored(config.PanicSafeword is null ? Theme.Muted : Theme.Ok,
            config.PanicSafeword is null ? "未设置安全词，可直接使用 /obpanic。" : "已为 /obpanic 设置安全词。");
        if (help is not null)
            IconGlyph.HelpMarker(help);
        ImGui.PopID();
    }
}
