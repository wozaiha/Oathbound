using System;
using System.Numerics;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

/// First-run window, shown before the main window needs Role/pairing state. Writes the same config fields Settings uses.
public sealed class WelcomeWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private string triggerPhraseInput = "";
    private static readonly string[] RoleNames = ["服从者", "主人", "可切换"];

    public WelcomeWindow(Plugin plugin) : base("欢迎使用 Oathbound###OathboundWelcome")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse;
        Size = new Vector2(480, 320);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 280), MaximumSize = new Vector2(700, 500) };
    }

    public void Dispose() { }

    public override void OnOpen() => triggerPhraseInput = plugin.Configuration.TriggerPhrase;

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        var config = plugin.Configuration;

        using (Card.Begin("welcomeCard", new Vector2(0, -ImGui.GetFrameHeightWithSpacing())))
        {
            ImGui.TextWrapped("欢迎！请先选择身份，并设置触发聊天反应的短语。之后可随时在设置中更改。");
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var roleIndex = config.Role switch { PluginRole.Owner => 1, PluginRole.Switch => 2, _ => 0 };
            if (ImGui.Combo("身份", ref roleIndex, RoleNames, RoleNames.Length))
                config.Role = roleIndex switch { 1 => PluginRole.Owner, 2 => PluginRole.Switch, _ => PluginRole.Sub };
            IconGlyph.HelpMarker("服从者接收命令，主人发送命令，选择「可切换」则两者皆可。之后可更改。");

            ImGui.Spacing();
            ImGui.InputTextWithHint("触发短语", "例如 command", ref triggerPhraseInput, 32);
            IconGlyph.HelpMarker("用于触发聊天反应的开头短语，例如「collar kneel」。主人发送的命令不使用此短语。");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            IconGlyph.WrappedDisabled("点击「继续」后将播放简短的入门教程。点击各模块标题栏的问号可查看相应教程。");
        }

        using var primary = Theme.PushPrimaryButton();
        if (ImGui.Button("继续"))
        {
            config.TriggerPhrase = triggerPhraseInput;
            config.HasCompletedWelcome = true;
            config.Save();
            IsOpen = false;
            plugin.Tutorial.StartOverviewIfUnseen(config.Role);
        }
    }
}
