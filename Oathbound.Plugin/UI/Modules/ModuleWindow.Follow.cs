using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private void DrawFollowLeashModule()
    {
        var config = plugin.Configuration;
        DrawFixedWordRow("leashFixed",
            new FixedWordInfo("牵引", ControlWords.Leash, "系上主人指定长度的牵引绳。你可在范围内自由移动，超出时会被牵着走。"),
            new FixedWordInfo("解除牵引", ControlWords.Unleash, "解除牵引，恢复完整的移动控制。"));

        using (Section.Begin("leashLimit", "牵引绳长度"))
        {
            var follow = config.Aliases.Follow;
            var maxLength = follow.MaxLeashLengthYalms;
            ItemWidth(200);
            if (ImGui.SliderInt("可接受的最大长度（码）##subLeashMax", ref maxLength, LengthOption.MinYalms, LengthOption.MaxYalms))
            {
                follow.MaxLeashLengthYalms = Math.Clamp(maxLength, LengthOption.MinYalms, LengthOption.MaxYalms);
                config.Save();
            }
            IconGlyph.HelpMarker("主人设置的长度超过上限时，将缩短至此值。");
        }

        using (Section.Begin("leashMoodle", "附加状态"))
        {
            var follow = config.Aliases.Follow;
            if (DrawAttachedMoodlePicker("leash", follow.AttachedMoodle, config, out var leashMoodle))
            {
                follow.AttachedMoodle = leashMoodle;
                config.Save();
            }
        }
    }

    /// Only changes what this client draws; the leash keeps working with its line hidden.
    /// Sharing has no switch, so it's at least always said plainly.
    private void DrawSharedStatusNote()
    {
        if (plugin.SimpleHeelsIpc.IsAvailable)
            IconGlyph.WrappedDisabled("已安装 SimpleHeels。与你同步且使用 Oathbound 的玩家与你互相可见牵引绳和状态图标。仅卸载 SimpleHeels 才能关闭此功能。");
        else
            IconGlyph.WrappedDisabled("安装 SimpleHeels 后，你可以与同步的 Oathbound 玩家互相看到牵引绳和状态图标。");
    }

    private void DrawLeashLineSection(PluginConfig config, bool isOwner)
    {
        using var box = Section.Begin("leashAppearance", "牵引线");
        DrawSharedStatusNote();
        var shown = config.ShowLeashLine;
        var rows = new List<OptionRow>
        {
            new("显示", "仅影响本地显示。隐藏不会解除牵引。", _ =>
            {
                var showLeash = config.ShowLeashLine;
                if (ImGui.Checkbox("显示牵引线", ref showLeash))
                {
                    config.ShowLeashLine = showLeash;
                    config.Save();
                }
            }),
            new("样式", "带手柄的链条或普通线条，仅影响本地显示。", width =>
            {
                using var disabled = ImRaii.Disabled(!shown);
                var style = (int)config.LeashStyle;
                ImGui.SetNextItemWidth(Math.Min(width, Scaled(140)));
                if (ImGui.Combo("##leashStyle", ref style, "链条\0线条\0"))
                {
                    config.LeashStyle = (LeashStyle)style;
                    config.Save();
                }
            }),
            new("3D 牵引绳", "实验功能。使用 3D 模型显示附近的牵引绳。需要 Penumbra，仅本机可见，不发送数据也不更改角色。", _ =>
            {
                using var disabled = ImRaii.Disabled(!shown);
                var show3D = config.Show3DLeash;
                if (ImGui.Checkbox("3D 牵引绳（实验性）", ref show3D))
                {
                    config.Show3DLeash = show3D;
                    config.Save();
                }
                Status.Line(plugin.LeashModel.Status);
            }),
            new("在窗口上方", "在游戏窗口和快捷栏上方绘制，仍会被墙壁遮挡。也适用于束缚和笼子边界。", _ =>
            {
                using var disabled = ImRaii.Disabled(!shown);
                var overUi = config.DrawOverGameUi;
                if (ImGui.Checkbox("在游戏窗口上方绘制", ref overUi))
                {
                    config.DrawOverGameUi = overUi;
                    config.Save();
                }
            }),
        };
        if (!isOwner)
            rows.Add(new("他人可见内容", "安装了 Oathbound 和 SimpleHeels 的同步玩家可看到牵引绳。关闭后，乳夹链和尾塞牵引绳在对方看来都是连接项圈的链条。", _ =>
            {
                var showIntimate = config.ShowIntimateLeashesToOthers;
                if (ImGui.Checkbox("向他人显示私密部位的牵引绳", ref showIntimate))
                {
                    config.ShowIntimateLeashesToOthers = showIntimate;
                    config.Save();
                }
            }));
        rows.Add(new("重置", "恢复最大亮度和不透明度，颜色由主人选择。", _ =>
        {
            if (ImGui.Button("重置##leashAppearance"))
            {
                config.LeashBrightness = 1f;
                config.LeashOpacity = 1f;
                config.Save();
            }
        }));
        rows.AddRange(
        [
            new("亮度", "线条亮度。", width =>
            {
                using var disabled = ImRaii.Disabled(!shown);
                var brightness = (int)MathF.Round(config.LeashBrightness * 100f);
                ImGui.SetNextItemWidth(Math.Min(width, Scaled(280)));
                if (ImGui.SliderInt("##leashBrightness", ref brightness, (int)(PluginConfig.MinLeashBrightness * 100f), 100, "%d%%"))
                {
                    config.LeashBrightness = brightness / 100f;
                    config.Save();
                }
            }),
            new("不透明度", "线条透明程度。", width =>
            {
                using var disabled = ImRaii.Disabled(!shown);
                var opacity = (int)MathF.Round(config.LeashOpacity * 100f);
                ImGui.SetNextItemWidth(Math.Min(width, Scaled(280)));
                if (ImGui.SliderInt("##leashOpacity", ref opacity, (int)(PluginConfig.MinLeashOpacity * 100f), 100, "%d%%"))
                {
                    config.LeashOpacity = opacity / 100f;
                    config.Save();
                }
            }),
            new("乳夹", "调整乳夹在身体上的显示位置。按住 Ctrl 点击滑块可输入数值。仅影响本地所有服从者的显示。", width =>
            {
                ClampSlider("向外##clampOut", config.NippleClampOut, v => config.NippleClampOut = v);
                ClampSlider("高度##clampHeight", config.NippleClampHeight, v => config.NippleClampHeight = v);
                ClampSlider("间距##clampSpread", config.NippleClampSpread, v => config.NippleClampSpread = v);
                if (ImGui.Button("重置##clampAdjust"))
                {
                    config.NippleClampOut = config.NippleClampHeight = config.NippleClampSpread = 0;
                    config.Save();
                }

                void ClampSlider(string label, int current, Action<int> set)
                {
                    ImGui.SetNextItemWidth(Math.Min(width, Scaled(200)));
                    if (ImGui.SliderInt(label, ref current, -PluginConfig.MaxClampAdjust, PluginConfig.MaxClampAdjust))
                    {
                        set(current);
                        config.Save();
                    }
                }
            }),
        ]);
        DrawOptionRows("leashLineOptions", rows.ToArray());
#if DEBUG
        DrawDebugLeashTest();
#endif
    }

    /// With a Sub selected, edits the leash Leash sends to them; otherwise the defaults new Subs start from.
    private IEnumerable<OptionRow> OwnerLeashLookRows(PluginConfig config, bool canSend)
    {
        if (config.ActivePairing is not { Direction: PairingDirection.OwnerSide, IsPaired: true } pairing)
        {
            yield return new("默认金属", "新服从者的牵引绳默认金属颜色。", _ =>
            {
                var metal = config.DefaultLeashMetal;
                if (LeashPickerWindow.Swatches("defMetal", LeashPalette.PickerMetals, LeashPalette.Metals, ref metal, LeashPalette.MetalLabel))
                {
                    config.DefaultLeashMetal = metal;
                    config.Save();
                }
            });
            yield return new("默认手柄", "新服从者的牵引绳默认手柄颜色。", _ =>
            {
                var handle = config.DefaultLeashHandle;
                if (LeashPickerWindow.Swatches("defHandle", LeashPalette.Handles.Keys, LeashPalette.Handles, ref handle, LeashPalette.MetalLabel))
                {
                    config.DefaultLeashHandle = handle;
                    config.Save();
                }
            });
            yield break;
        }

        var supportsTypes = pairing.PeerLeashTypes is not null;
        yield return new("牵引", $"为 {pairing.PeerName} 使用的牵引绳。", _ =>
        {
            var look = LeashPickerWindow.Remembered(config, pairing);
            if (LeashPickerWindow.TypeRadios("ownerLeashType", look.Type, type => LeashPickerWindow.UnavailableReason(pairing, type)) is { } picked)
                SaveLeashLook(config, pairing, look with { Type = picked });
        });
        yield return new("金属", "服从者可以看到你选择的颜色。", _ =>
        {
            var look = LeashPickerWindow.Remembered(config, pairing);
            var metal = look.Metal;
            using (ImRaii.Disabled(!supportsTypes))
                if (LeashPickerWindow.Swatches("ownerMetal", LeashPalette.PickerMetals, LeashPalette.Metals, ref metal, LeashPalette.MetalLabel))
                    SaveLeashLook(config, pairing, look with { Metal = metal });
        });
        yield return new("手柄", "你手中的手柄。", _ =>
        {
            var look = LeashPickerWindow.Remembered(config, pairing);
            var handle = look.Handle;
            using (ImRaii.Disabled(!supportsTypes))
                if (LeashPickerWindow.Swatches("ownerHandle", LeashPalette.Handles.Keys, LeashPalette.Handles, ref handle, LeashPalette.MetalLabel))
                    SaveLeashLook(config, pairing, look with { Handle = handle });
        });
        // Leash sends the checked one; a Sub already leashed only changes over when it's sent again.
        if (supportsTypes && plugin.OwnerStatusEstimates.For(pairing) is { Leashed: true } estimate
            && estimate.LeashLook != LeashPickerWindow.ToSend(config, pairing))
            yield return new("", "", _ =>
            {
                Status.Line(StatusKind.Info, $"{pairing.PeerName} 仍戴着 {LeashPalette.TypeLabel(estimate.LeashLook.Type).ToLowerInvariant()} 牵引绳。");
                SendButton.Draw(plugin, new SendSpec("leashSwap", "立即换成此款")
                {
                    Command = OwnerMoodleOverride.ForSend(config, ControlWords.Leash, null),
                    Pairing = pairing,
                    BlockedReason = canSend ? null : "暂时无法发送。",
                });
            });
        yield return new("选择牵引绳", "开启后每次牵引都要选择款式，关闭后直接使用此处的选择。", _ =>
        {
            var ask = pairing.AskLeashLook;
            if (ImGui.Checkbox($"每次牵引 {pairing.PeerName} 时询问", ref ask))
            {
                pairing.AskLeashLook = ask;
                config.Save();
            }
        });
    }

    private static void SaveLeashLook(PluginConfig config, PairingState pairing, LeashLook look)
    {
        pairing.LastLeashLook = look.Format();
        config.Save();
    }

#if DEBUG
    /// Debug builds only: draws a leash from you to your target to check the visuals. It moves no one and sends nothing.
    private void DrawDebugLeashTest()
    {
        var renderer = plugin.DebugLeashRenderer;
        ImGui.TextDisabled("调试");
        if (renderer.DebugTarget is null)
        {
            var target = Plugin.TargetManager.Target as Dalamud.Game.ClientState.Objects.Types.ICharacter;
            using (ImRaii.Disabled(target is null))
                if (ImGui.Button("牵引当前目标（外观测试）"))
                {
                    renderer.DebugTarget = target!.GameObjectId;
                    renderer.DebugOwner = null;
                }
            ImGui.SameLine();
            using (ImRaii.Disabled(Plugin.ObjectTable.LocalPlayer is null))
                if (ImGui.Button("牵引自己（外观测试）"))
                {
                    renderer.DebugTarget = Plugin.ObjectTable.LocalPlayer!.GameObjectId;
                    renderer.DebugOwner = target?.GameObjectId;
                }
            IconGlyph.HelpMarker("由当前目标握住牵引绳，未选中目标时由自己握住。");
        }
        else if (ImGui.Button("停止牵引测试"))
        {
            renderer.DebugTarget = null;
            renderer.DebugOwner = null;
        }

        ImGui.SameLine();
        if (ImGui.Button("记录骨骼"))
        {
            var who = (renderer.DebugTarget is { } id ? Plugin.ObjectTable.SearchById(id) : Plugin.ObjectTable.LocalPlayer)
                as Dalamud.Game.ClientState.Objects.Types.ICharacter;
            if (who is not null)
                Plugin.Log.Information($"Skeleton bones of the leash test's Sub: {string.Join(", ", Oathbound.Plugin.Safety.BoneLocator.AllBoneNames(who))}");
        }
        IconGlyph.HelpMarker("将测试对象或你自己的全部骨骼写入 Dalamud 日志（/xllog）。");

        var length = renderer.DebugLength;
        ImGui.SetNextItemWidth(Scaled(200));
        if (ImGui.SliderInt("测试牵引绳长度##debugLength", ref length, LengthOption.MinYalms, LengthOption.MaxYalms, "%d 码"))
            renderer.DebugLength = length;

        IconGlyph.WrappedDisabled($"牵引：{renderer.DebugStatus}");
        IconGlyph.WrappedDisabled($"绘制：{plugin.DebugWorldStrokes.DebugState}");
        var showBones = renderer.DebugShowBones;
        if (ImGui.Checkbox("显示定位骨骼和地面", ref showBones))
            renderer.DebugShowBones = showBones;
        IconGlyph.HelpMarker("牵引绳下方的绿色标记表示检测到地面，红色表示补全的地面。");
        var tuning = renderer.Tuning;
        ImGui.SetNextItemWidth(Scaled(200));
        ImGui.SliderFloat("乳夹距离##debugFit", ref tuning.NippleReach, 0f, 0.5f, "%.3f");
        ImGui.SetNextItemWidth(Scaled(200));
        ImGui.SliderFloat("乳夹距离（IVCS）##debugFit", ref tuning.NippleReachPhysics, 0f, 0.5f, "%.3f");
        ImGui.SetNextItemWidth(Scaled(200));
        ImGui.SliderFloat("环下垂距离##debugFit", ref tuning.NippleRingDrop, 0f, 0.4f, "%.3f");
        ImGui.SetNextItemWidth(Scaled(200));
        ImGui.SliderFloat("尾塞深度##debugFit", ref tuning.PlugDepth, 0f, 1.5f, "%.3f");
        ImGui.SetNextItemWidth(Scaled(200));
        ImGui.SliderFloat("尾塞下垂距离##debugFit", ref tuning.PlugDrop, -0.3f, 0.4f, "%.3f");

        var look = renderer.DebugLook;
        if (LeashPickerWindow.TypeRadios("debugLeashType", look.Type) is { } picked)
            look = look with { Type = picked };
        var metal = look.Metal;
        var handle = look.Handle;
        if (LeashPickerWindow.Swatches("debugMetal", LeashPalette.Metals.Keys, LeashPalette.Metals, ref metal, LeashPalette.MetalLabel))
            look = look with { Metal = metal };
        if (LeashPickerWindow.Swatches("debugHandle", LeashPalette.Handles.Keys, LeashPalette.Handles, ref handle, LeashPalette.MetalLabel))
            look = look with { Handle = handle };
        renderer.DebugLook = look;
    }
#endif

    private bool tieOffTimed;
    private int tieOffMinutes = 10;

    /// Tie off sends a round cage at the Owner's spot; the leash stays engaged under it and pulls again on Untie.
    private void DrawHitchingPostSection(bool canSend)
    {
        if (plugin.Configuration.ActivePairing is not { Direction: PairingDirection.OwnerSide } pairing)
            return;
        using var box = Section.Begin("leashPost", "拴柱");
        var name = pairing.PeerName ?? "你的服从者";
        if (plugin.OwnerCageStatus.HoldingPost(pairing) is { } post)
        {
            IconGlyph.WrappedDisabled($"已将 {name} 拴在 {post.PlaceLabel} 的柱子上（绳长 {post.Radius:0} 码）。");
            SendButton.Draw(plugin, new SendSpec("leashUntie", "解开") { Custom = SendNotice.Cage(() => CageSendAction.TryOpen(plugin)) });
            IconGlyph.HelpMarker("解除拴柱。如果仍处于牵引状态，对方会继续跟随你。");
            return;
        }

        if (plugin.OwnerCageStatus.RefusalFor(pairing) is { Post: true } refusedPost)
            Status.Line(StatusKind.Error, $"{name} 的客户端拒绝了拴柱：{refusedPost.Code.ToOwnerText()}。");

        // A leash counts once it's in the estimate: applied, unanswered, or sent to a version that doesn't confirm.
        if (plugin.OwnerStatusEstimates.For(pairing) is not { Leashed: true } estimate)
        {
            var leashMark = plugin.OwnerStatusEstimates.ForBanner(pairing)?.MarkFor("follow");
            IconGlyph.WrappedDisabled(leashMark?.State == CommandConfirmation.Waiting
                ? $"等待 {name} 的客户端确认牵引后才能拴住。"
                : $"请先牵引 {name}，再将其拴在这里。");
            return;
        }

        IconGlyph.WrappedDisabled($"把 {name} 拴在脚下的柱子上，绳长 {estimate.LeashLength:0} 码。与笼子一样，解开前对方不能离开或更改权限。需要笼子权限，紧急停止始终可解除。");
        Layout.ItemWidth(120);
        var mode = tieOffTimed ? 1 : 0;
        if (ImGui.Combo("##tieOffLock", ref mode, TieOffLockModes, TieOffLockModes.Length))
            tieOffTimed = mode == 1;
        if (tieOffTimed)
        {
            ImGui.SameLine();
            Layout.ItemWidth(80);
            if (ImGui.InputInt("分钟##tieOffMinutes", ref tieOffMinutes, 5, 60))
                tieOffMinutes = Math.Clamp(tieOffMinutes, 1, 7 * 24 * 60);
        }
        ImGui.SameLine();
        SendButton.Draw(plugin, new SendSpec("leashTieOff", "拴在此处")
        {
            Custom = SendNotice.Cage(() => CageSendAction.TryTieOff(plugin, (int)MathF.Round(estimate.LeashLength), tieOffTimed ? tieOffMinutes * 60 : null)),
        });
    }

    private static readonly string[] TieOffLockModes = ["直到解开", "定时"];

    private void DrawFollowQuickSectionBody(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Follow;

        // Custom follow words saved by an older version are listed so they can be removed.
        using (Section.Begin("followQuickCommands", "命令"))
        {
            var quickConfig = plugin.Configuration.QuickCommands;
            DrawCommandButtons(canSend,
                new RowCommand("牵引", ControlWords.Leash, FixedActionIds.LeashDefault, "发送时使用下方选项。"),
                new RowCommand("解除牵引", ControlWords.Unleash, FixedActionIds.UnleashDefault));

            Section.SubHeading("牵引选项");
            // Used wherever the Leash command is sent.
            var leashRows = new List<OptionRow>(OwnerLeashLookRows(plugin.Configuration, canSend));
            leashRows.AddRange([
                new OptionRow("长度", "服从者可以离开你的最远距离，单位为码。对方可能设置了更短的上限。", width =>
                {
                    var leashLength = quickConfig.LeashLengthYalms;
                    ImGui.SetNextItemWidth(Math.Min(width, Scaled(280)));
                    if (ImGui.SliderInt("##ownerLeashLength", ref leashLength, LengthOption.MinYalms, LengthOption.MaxYalms, "%d 码"))
                    {
                        quickConfig.LeashLengthYalms = Math.Clamp(leashLength, LengthOption.MinYalms, LengthOption.MaxYalms);
                        plugin.Configuration.Save();
                    }
                }),
                new OptionRow("状态效果", "牵引时施加的状态效果。「服从者默认值」使用对方自己的选择。", width =>
                {
                    var leashMoodle = quickConfig.LeashMoodleOverride;
                    ImGui.SetNextItemWidth(Math.Min(width, Scaled(280)));
                    OwnerMoodleOverride.Draw("leash", plugin.Configuration, ref leashMoodle, bare: true);
                    if (leashMoodle != quickConfig.LeashMoodleOverride)
                    {
                        quickConfig.LeashMoodleOverride = leashMoodle;
                        plugin.Configuration.Save();
                    }
                }),
                new OptionRow("副本内", "服从者进入副本时暂停牵引，离开后恢复。下次发送牵引命令时生效。", _ =>
                {
                    var pauseInDuties = quickConfig.PauseLeashInDuties;
                    if (ImGui.Checkbox("暂停牵引##ownerPauseLeashInDuties", ref pauseInDuties))
                    {
                        quickConfig.PauseLeashInDuties = pauseInDuties;
                        plugin.Configuration.Save();
                    }
                }),
            ]);
            DrawOptionRows("ownerLeashOptions", leashRows.ToArray());
        }

        DrawLeashHotkeySection();
        DrawHitchingPostSection(canSend);

        if (quick.Count == 0)
            return;

        using var legacyBox = Section.Begin("followQuickLegacy", "旧版自定义跟随指令");
        IconGlyph.WrappedDisabled("当前版本仅识别 leash / unleash，可删除旧版保存的这些指令。");
        foreach (var cmd in quick.ToArray())
            DrawSavedQuickRow(cmd, quick, canSend);
    }

    private static readonly string[] LeashHotkeyModeNames = ["按一次牵引，再按一次解除", "仅按住时牵引"];

    private void DrawLeashHotkeySection()
    {
        var config = plugin.Configuration;
        var hotkey = plugin.LeashHotkey;
        using var box = Section.Begin("leashHotkey", "牵引热键");
        DrawOptionRows("leashHotkeyOptions",
            new OptionRow("按键", "对顶部选中的服从者切换牵引状态，使用与牵引按钮相同的款式。游戏也会响应此按键。", _ =>
            {
                if (hotkey.Capturing)
                {
                    ImGui.AlignTextToFramePadding();
                    Status.Line(StatusKind.Info, "请按下要使用的键（Esc 取消）…");
                    ContinueRowOrWrap(ButtonWidth("取消"));
                    if (ImGui.Button("取消##leashHotkeyCapture"))
                        hotkey.CancelCapture();
                    return;
                }
                var bound = config.LeashHotkey != VirtualKey.NO_KEY;
                if (ImGui.Button($"{(bound ? config.LeashHotkey.GetFancyName() : "未设置")}##leashHotkeyBind"))
                    hotkey.BeginCapture();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("点击后按下要使用的键。");
                if (bound)
                {
                    ContinueRowOrWrap(ButtonWidth("清除"));
                    if (ImGui.Button("清除##leashHotkey"))
                        hotkey.Clear();
                }
                if (hotkey.CaptureError is { } error)
                    Status.Line(StatusKind.Error, error);
            }),
            new OptionRow("模式", "单击模式切换牵引，按住模式仅在按住期间牵引。", width =>
            {
                var mode = (int)config.LeashHotkeyMode;
                ImGui.SetNextItemWidth(Math.Min(width, Scaled(280)));
                if (ImGui.Combo("##leashHotkeyMode", ref mode, LeashHotkeyModeNames, LeashHotkeyModeNames.Length))
                {
                    config.LeashHotkeyMode = (LeashHotkeyMode)mode;
                    config.Save();
                }
            }));
    }
}
