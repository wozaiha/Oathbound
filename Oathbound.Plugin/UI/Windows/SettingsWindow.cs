using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Oathbound.Plugin.Relay;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

public enum SettingsTab { Identity, Characters, Permissions, Tos, Diagnostics }

/// Role, pairing, trigger phrase, permissions and acknowledgements. Visible regardless of Role.
public class SettingsWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly CodePairingView codePairingView;
    private readonly RecoveryView recoveryView;
    private bool confirmingIdentityReset;
    private Guid? confirmingUnpairId;
    private bool charactersTabWasOpen;
    private string triggerPhraseInput = "";

    /// Session-only test feedback; each entry auto-clears shortly after being shown.

    private const long TestResultDisplayMs = 4_000;

    private static readonly string[] RoleNames = ["服从者", "主人", "可切换"];

    public SettingsWindow(Plugin plugin) : base("Oathbound - 设置###CollarSettingsWindow")
    {
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(460, 700), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        this.plugin = plugin;
        codePairingView = new CodePairingView(plugin);
        recoveryView = new RecoveryView(plugin);
    }

    public void Dispose() { }

    private SettingsTab? selectTab;

    public void ShowTab(SettingsTab tab)
    {
        selectTab = tab;
        IsOpen = true;
        BringToFront();
    }

    public void ShowPermissionsTab() => ShowTab(SettingsTab.Permissions);

    private ImGuiTabItemFlags TabFlags(SettingsTab? requested, SettingsTab tab) =>
        requested == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

    public override void OnOpen()
    {
        var config = plugin.Configuration;
        triggerPhraseInput = config.TriggerPhrase;
    }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    /// One chip per dependency, with its exact state in the tooltip.
    private void DrawDependencyHeader()
    {
        var status = plugin.DependencyStatus;
        IconGlyph.Text(FontAwesomeIcon.PuzzlePiece, "依赖插件");
        IconGlyph.HelpMarker("Oathbound 支持的插件和应用。悬停查看详情。主人发送命令无需安装这些依赖。");

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var available = ImGui.GetContentRegionAvail().X;
        var used = 0f;
        foreach (var dependency in DependencyStatusService.All)
        {
            var state = status.Get(dependency.Id);
            var color = state == DependencyState.Ready ? Theme.Ok : Theme.Error;

            var width = ImGui.CalcTextSize(dependency.Name).X + Layout.Scaled(18f);
            if (used > 0f && used + spacing + width <= available)
                ImGui.SameLine();
            else
                used = 0f;
            used += (used > 0f ? spacing : 0f) + width;

            ImGui.BeginGroup();
            using (ImRaii.PushFont(Plugin.PluginInterface.UiBuilder.FontIcon))
            using (ImRaii.PushColor(ImGuiCol.Text, color))
                ImGui.TextUnformatted(FontAwesomeIcon.Circle.ToIconString());
            ImGui.SameLine(0f, Layout.Scaled(4f));
            ImGui.TextUnformatted(dependency.Name);
            ImGui.EndGroup();

            if (ImGui.IsItemHovered())
            {
                var described = DependencyStatusService.Describe(state);
                var stateText = char.ToUpperInvariant(described[0]) + described[1..];
                ImGui.SetTooltip($"{dependency.Name}：{stateText}\n用途：{dependency.Purpose}\n需要安装的一方：{dependency.WhoNeedsIt}");
            }
        }
    }

    public override void Draw()
    {
        var config = plugin.Configuration;

        using (Section.Begin("dependenciesCard"))
            DrawDependencyHeader();

        if (!ImGui.BeginTabBar("settingsTabs"))
            return;

        var requested = selectTab;
        selectTab = null;

        if (ImGui.BeginTabItem("身份与配对", TabFlags(requested, SettingsTab.Identity)))
        {
            DrawIdentityCard(config);
            using (Section.Begin("recoveryCard"))
                recoveryView.Draw();
            using (Section.Begin("tutorialCard"))
                DrawTutorialCard(config);
            using (Section.Begin("achievementsCard"))
                DrawAchievementsCard(config);
            using (Section.Begin("chatCard"))
                DrawChatCard(config);
            ImGui.EndTabItem();
        }

        var charactersOpen = ImGui.BeginTabItem("角色", TabFlags(requested, SettingsTab.Characters));
        // Opening the tab reads the partners' latest records from the relay instead of waiting for the next check.
        if (charactersOpen && !charactersTabWasOpen)
            plugin.OwnerCageStatus.RequestRefresh();
        charactersTabWasOpen = charactersOpen;
        if (charactersOpen)
        {
            IconGlyph.Text(FontAwesomeIcon.Users, "角色");
            ImGui.Separator();
            using (Section.Begin("characters"))
                DrawCharactersSection(config, config.Pairings.Where(p => p.IsPaired).ToList());
            ImGui.EndTabItem();
        }

        // Only a Sub accepts anything from a peer, so an Owner gets an explanation.
        if (ImGui.BeginTabItem("权限", TabFlags(requested, SettingsTab.Permissions)))
        {
            if (config.Role == PluginRole.Owner)
                IconGlyph.WrappedDisabled("权限仅对服从者生效。请在「身份与配对」中切换身份后设置。");
            else
            {
                using (Section.Begin("permissionsCard"))
                    plugin.ModuleWindow.DrawPermissionsCard();
                using (Section.Begin("redrawCard"))
                    DrawRedrawCard(config);
                using (Section.Begin("builtinMoodlesCard"))
                    DrawBuiltinMoodlesCard(config);
            }
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("服务条款", TabFlags(requested, SettingsTab.Tos)))
        {
            if (plugin.CageService.IsCaged)
                Status.Line(StatusKind.Caution, "你在笼中，开笼前无法更改这些设置。紧急停止仍可开笼。");
            using (ImRaii.Disabled(plugin.CageService.IsCaged))
            {
                using (Section.Begin("tosCard"))
                    DrawTosCard(config);
                using (Section.Begin("customChatCard"))
                    DrawCustomChatCard(config);
                using (Section.Begin("toyControlCard"))
                    DrawToyControlCard(config);
                using (Section.Begin("toyTriggersCard"))
                    DrawToyTriggersCard(config);
                using (Section.Begin("rulebookCard"))
                    DrawRulebookCard(config);
                using (Section.Begin("cageCard"))
                    DrawCageCard(config);
            }
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("诊断", TabFlags(requested, SettingsTab.Diagnostics)))
        {
            using (Section.Begin("diagnosticsCard"))
                DrawDiagnosticsCard();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private bool diagnosticsProblemsOnly;
    private long diagnosticsCopiedAt;

    private void DrawDiagnosticsCard()
    {
        IconGlyph.Text(FontAwesomeIcon.Stethoscope, "近期事件");
        IconGlyph.HelpMarker("本次会话的操作记录，最新事件排在前面。记录仅保存在本地。");

        var entries = Diagnostics.DiagnosticsLog.Snapshot();
        if (ImGui.Button("复制报告"))
        {
            ImGui.SetClipboardText(Diagnostics.DiagnosticsReport.Build(plugin, entries));
            diagnosticsCopiedAt = Environment.TickCount64;
        }
        ImGui.SameLine();
        ImGui.Checkbox("仅显示问题", ref diagnosticsProblemsOnly);
        if (diagnosticsCopiedAt != 0 && Environment.TickCount64 - diagnosticsCopiedAt < TestResultDisplayMs)
            Status.Line(StatusKind.Ok, "已复制。可在与开发者沟通时粘贴报告。");
        IconGlyph.WrappedDisabled("报告包含插件和 Dalamud 版本、检测到的插件、你的身份、 " +
            "配对数量及这些事件。你和伙伴的角色名、服务器、代码与标识符均已脱敏。 " +
            "模组与动画名称会保留。发送前请检查是否提及其他人。");

        var shown = diagnosticsProblemsOnly
            ? entries.Where(e => e.Level >= Serilog.Events.LogEventLevel.Warning).ToList()
            : entries.ToList();
        if (shown.Count == 0)
        {
            IconGlyph.WrappedDisabled(diagnosticsProblemsOnly ? "本次会话没有警告或错误。" : "本次会话暂无记录。");
            return;
        }

        using var child = ImRaii.Child("diagnosticsEvents", new Vector2(0, Layout.Scaled(360f)), true);
        foreach (var entry in shown)
        {
            var color = entry.Level switch
            {
                >= Serilog.Events.LogEventLevel.Error => Theme.Error,
                Serilog.Events.LogEventLevel.Warning => Theme.Caution,
                _ => Theme.Muted,
            };
            ImGui.TextColored(color, $"{entry.Utc.ToLocalTime():HH:mm:ss} {Diagnostics.DiagnosticsReport.Short(entry.Level)}");
            ImGui.SameLine();
            ImGui.TextWrapped(entry.Message);
        }
    }

    private void DrawIdentityCard(PluginConfig config)
    {
        var subLocked = config.HasActiveSubSidePairing;
        var activePairings = config.Pairings.Where(p => p.IsPaired).ToList();

        IconGlyph.Text(FontAwesomeIcon.UserShield, "身份与配对");
        ImGui.Separator();

        using (Section.Begin("yourPairings", activePairings.Count > 0 ? $"你的配对（{activePairings.Count}）" : "你的配对"))
            DrawPairingsList(config, activePairings);

        using (Section.Begin("pairWith", "添加配对"))
            DrawPairWithSection(config);

        using (Section.Begin("roleTrigger", "身份与触发短语"))
            DrawRoleSection(config, subLocked);

        using (Section.Begin("deviceIdentity"))
            DrawDeviceIdentitySection();
    }

    /// Unpair asks for confirmation; see PanicHandler.ReleasePairing for what it does.
    private void DrawPairingsList(PluginConfig config, List<PairingState> activePairings)
    {
        if (activePairings.Count == 0)
        {
            IconGlyph.WrappedColored(Theme.TextMuted, "尚未配对，请在下方生成或输入配对码。");
            DrawRevocationDeliveryStatus(config);
            return;
        }

        const int visibleRows = 6;
        var rowHeight = ImGui.GetFrameHeightWithSpacing();
        var listHeight = rowHeight * (Math.Min(activePairings.Count, visibleRows) + 1) + ImGui.GetStyle().WindowPadding.Y * 2;
        // Section.List is the scrolling child, so the table itself doesn't scroll.
        using (Section.List("pairingsList", listHeight))
        {
            if (ImGui.BeginTable("pairingsTable", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("一方", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("主人").X);
                ImGui.TableSetupColumn("角色", ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("##unpair", ImGuiTableColumnFlags.WidthFixed, Layout.ButtonWidth("解除配对"));
                ImGui.TableHeadersRow();

                foreach (var p in activePairings)
                {
                    ImGui.PushID(p.Id.ToString());
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    var owns = p.Direction == PairingDirection.OwnerSide;
                    ImGui.TextColored(owns ? Theme.Accent : Theme.Ok, owns ? "拥有" : "主人");

                    ImGui.TableNextColumn();
                    ImGui.TextWrapped($"{p.PeerName}@{p.PeerWorld}");
                    // Wrapping text after SameLine in a narrow cell breaks it one character per line.
                    if (config.ActivePairing?.Id == p.Id)
                    {
                        Layout.ContinueRowOrWrap(ImGui.CalcTextSize("（当前）").X);
                        ImGui.TextDisabled("（当前）");
                    }

                    ImGui.TableNextColumn();
                    PeerRelayStatus.Draw(plugin, p);

                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(confirmingUnpairId is not null))
                    {
                        if (ImGui.Button("解除配对"))
                            confirmingUnpairId = p.Id;
                    }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
        }

        if (confirmingUnpairId is { } unpairId)
        {
            if (activePairings.FirstOrDefault(p => p.Id == unpairId) is { } target)
            {
                Status.Line(StatusKind.Caution, $"确定与 {target.PeerName}@{target.PeerWorld} 解除配对吗？此操作与紧急停止一样，会还原套装、称号、移动锁定和束缚。如果项圈来自此配对，也会一并移除。操作无法撤销，其他配对不受影响。");
                if (ConfirmDelete.DestructiveButton("确认解除配对"))
                {
                    plugin.PanicHandler.ReleasePairing(target);
                    confirmingUnpairId = null;
                }
                ImGui.SameLine();
                if (ImGui.Button("取消##unpairCancel"))
                    confirmingUnpairId = null;
            }
            else
            {
                confirmingUnpairId = null; // That pairing ended some other way while the prompt was open.
            }
        }

        DrawRevocationDeliveryStatus(config);
    }

    /// Which of this install's characters the pairings know about, and which of each peer's characters count as them.
    private void DrawCharactersSection(PluginConfig config, List<PairingState> activePairings)
    {
        var records = plugin.CharacterRecords;
        IconGlyph.WrappedDisabled("所有配对都会将已关联角色视为你本人。无论是否关联，限制都会对所有角色生效。");

        ImGui.TextUnformatted("你的角色");
        if (records.Current is { } current && config.FindMyCharacter(current.Name, current.World) is null)
        {
            ImGui.BulletText($"{current}（当前角色，未关联）");
            ImGui.SameLine();
            if (ImGui.Button("关联##linkCurrent")) records.LinkCurrent();
        }
        foreach (var mine in config.MyCharacters.ToList())
        {
            ImGui.PushID($"mine_{mine}");
            var state = mine.State switch
            {
                MyCharacterState.Linked => "已关联",
                MyCharacterState.Never => "从未关联",
                _ => "未关联",
            };
            ImGui.BulletText($"{mine} ({state})");
            ImGui.SameLine();
            if (mine.State == MyCharacterState.Linked)
            {
                using (ImRaii.Disabled(!records.CanUnlink(mine)))
                    if (ImGui.Button("取消关联")) records.SetMine(mine.Name, mine.World, MyCharacterState.Unlinked);
                if (!records.CanUnlink(mine) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("这是你唯一关联的角色。如需结束配对，请使用解除配对功能。");
            }
            else if (ImGui.Button("关联"))
            {
                records.SetMine(mine.Name, mine.World, MyCharacterState.Linked);
            }
            ImGui.PopID();
        }
        if (config.MyCharacters.Count == 0 && records.Current is null)
            IconGlyph.WrappedDisabled("请先登录以关联此角色。");

        foreach (var pairing in activePairings)
        {
            ImGui.PushID($"peerCharacters_{pairing.Id}");
            ImGui.Spacing();
            var peerIsOwner = pairing.Direction == PairingDirection.SubSide;
            var who = pairing.ConfirmedCharacters.FirstOrDefault()?.ToString() ?? "对方";
            ImGui.TextUnformatted(peerIsOwner ? $"你的主人 {who}" : $"你的服从者 {who}");
            foreach (var character in pairing.PeerCharacters.ToList())
            {
                ImGui.PushID(character.ToString());
                var state = character.State switch
                {
                    PeerCharacterState.Confirmed => character.Is(pairing.PeerName, pairing.PeerWorld) ? "已确认，当前角色" : "已确认",
                    PeerCharacterState.Pending => "等待你确认",
                    _ => "已拒绝",
                };
                ImGui.BulletText($"{character} ({state})");
                if (peerIsOwner)
                {
                    if (character.State != PeerCharacterState.Confirmed)
                    {
                        ImGui.SameLine();
                        if (ImGui.Button("确认")) records.Confirm(pairing, character);
                    }
                    if (character.State == PeerCharacterState.Pending)
                    {
                        ImGui.SameLine();
                        if (ImGui.Button("拒绝")) records.Reject(pairing, character);
                    }
                    if (records.CanRemove(pairing, character))
                    {
                        ImGui.SameLine();
                        if (ImGui.Button("移除")) records.Remove(pairing, character);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("停止接受此角色发出的命令。");
                    }
                }
                ImGui.PopID();
            }

            if (!peerIsOwner && config.LinkedCharacters.Any())
            {
                ImGui.TextDisabled("对方看到的你的角色：");
                foreach (var mine in config.LinkedCharacters)
                {
                    var state = CharacterRecordService.AcceptanceBySub(pairing, mine) switch
                    {
                        CharacterRecordService.SubAcceptance.Confirmed => "已确认",
                        CharacterRecordService.SubAcceptance.Waiting => "等待对方确认",
                        _ => "尚未上报",
                    };
                    ImGui.BulletText($"{mine} ({state})");
                }
                if (!pairing.PeerPublishesCharacters)
                    IconGlyph.WrappedDisabled("对方插件尚未发送角色列表。原配对角色仍可使用。如果对方使用 0.2.7 或更高版本登录后仍无变化，请检查对方的插件版本。");
            }
            ImGui.PopID();
        }
    }

    private void DrawRevocationDeliveryStatus(PluginConfig config)
    {
        var mostRecentDelivery = config.Pairings
            .Where(p => p.LastRevocationDeliveryStatus is { Length: > 0 })
            .OrderByDescending(p => p.LastRevocationDeliveryUpdatedAt)
            .FirstOrDefault();
        if (mostRecentDelivery?.LastRevocationDeliveryStatus is not { Length: > 0 } delivery)
            return;
        var label = delivery switch
        {
            "delivered" => "上次解除配对的通知已送达。",
            "pending" => "本地已解除配对，正在通知对方。",
            "expired" => "本地已解除配对，未能及时通知对方。",
            _ => "本地已解除配对，无法通知对方。",
        };
        IconGlyph.WrappedColored(delivery == "delivered" ? Theme.Ok : Theme.Caution, label);
    }

    private void DrawPairWithSection(PluginConfig config)
    {
        codePairingView.Draw(config);

        ImGui.Spacing();
        if (plugin.RelayClient.LastReachable is false)
            Status.Line(StatusKind.Error, "上次连接 Oathbound 服务器失败。配对和发送命令需要连接服务器，紧急停止始终可用。");
    }

    private void DrawRoleSection(PluginConfig config, bool subLocked)
    {
        using (ImRaii.Disabled(subLocked))
        {
            var roleIndex = config.Role switch { PluginRole.Owner => 1, PluginRole.Switch => 2, _ => 0 };
            Layout.ItemWidth(160);
            if (ImGui.Combo("身份", ref roleIndex, RoleNames, RoleNames.Length))
            {
                config.Role = roleIndex switch { 1 => PluginRole.Owner, 2 => PluginRole.Switch, _ => PluginRole.Sub };
                config.Save();
                plugin.Tutorial.StartOverviewIfUnseen(config.Role);
            }
        }
        IconGlyph.HelpMarker("服从者接收命令，主人发送命令，选择「可切换」则两者皆可。");

        Layout.ItemWidth(160);
        if (ImGui.InputText("触发短语", ref triggerPhraseInput, 32))
        {
            config.TriggerPhrase = triggerPhraseInput;
            config.Save();
        }
        IconGlyph.HelpMarker("用于触发聊天反应的开头短语，例如「collar kneel」。主人通过 Oathbound 直接发送的命令不使用此短语。");

        if (subLocked)
            IconGlyph.WrappedColored(Theme.TextMuted, "你仍有服从者身份的配对，需先在上方解除配对才能更改身份。");
    }

    /// Fingerprint only - never the key itself.
    private void DrawDeviceIdentitySection()
    {
        var identity = plugin.DeviceIdentityService;
        IconGlyph.Text(FontAwesomeIcon.Fingerprint, "设备身份");
        var fingerprint = identity.DeviceKeyId is { Length: >= 16 } id ? id[..16] : identity.DeviceKeyId ?? "（无）";
        ImGui.TextUnformatted($"指纹：{fingerprint}…");
        IconGlyph.HelpMarker("仅标识本次安装，不标识游戏角色。");

        if (!OperatingSystem.IsWindows())
        {
            Status.Line(StatusKind.Caution, "当前运行于 Wine 下，Wine 的 DPAPI 无法为私钥提供可靠的系统级保护。如果电脑遭到入侵，请在下方重置设备身份。");
        }

        var cooldownRemaining = identity.CooldownRemaining;
        using (ImRaii.Disabled(confirmingIdentityReset || cooldownRemaining is not null))
        {
            if (ImGui.Button("重置设备身份"))
                confirmingIdentityReset = true;
        }
        if (cooldownRemaining is { } remaining)
            Status.Line(StatusKind.Muted, $"{TimeText.Until(remaining)}可再次使用。");
        if (confirmingIdentityReset)
        {
            Status.Line(StatusKind.Caution, "此操作将结束此设备上的所有配对，且无法撤销。确定继续吗？");
            using (ImRaii.Disabled(!identity.CanReset))
            {
                if (ConfirmDelete.DestructiveButton("确认重置"))
                {
                    Plugin.FireAndForget(plugin.PairingService.ResetDeviceIdentityAsync(CancellationToken.None));
                    confirmingIdentityReset = false;
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("取消"))
                confirmingIdentityReset = false;
        }
    }

    private static void DrawRedrawCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Sync, "模组变更");
        ImGui.Separator();
        if (Layout.WrappedCheckbox("模组变更后重绘我的角色", config.RedrawAfterModChange, out var redraw))
        {
            config.RedrawAfterModChange = redraw;
            config.Save();
        }
        IconGlyph.HelpMarker("仅当动画、束缚或反应模组必须重绘才能显示时启用。Penumbra 本身可以重绘，每次额外重绘都会让同步插件重新发送角色数据，其他同步玩家会看到你的角色闪烁。");
    }

    private void DrawBuiltinMoodlesCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Tag, "Moodles");
        ImGui.Separator();
        if (Layout.WrappedCheckbox("使用 Oathbound 内置状态效果", config.UseBuiltinMoodles, out var use))
            plugin.MoodlesCommand.SetUseBuiltinMoodles(use);
        IconGlyph.HelpMarker("佩戴项圈、被牵引、入笼、受束缚、戴口塞或蒙眼时显示对应状态。这些状态不会加入你的 Moodles 库。你或主人为项圈、牵引绳或束缚指定的状态优先。");
        if (config.UseBuiltinMoodles && plugin.MoodlesIpc.BuiltinProblem is { } problem)
            Status.Line(StatusKind.Error, problem);
    }

    private static readonly string[] AchievementSoundNames =
        ["无提示音", .. Enumerable.Range(1, 16).Select(n => $"<se.{n}>")];

    /// Shown for both roles, so it sits outside the Sub-only permissions block.
    private void DrawAchievementsCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Trophy, "成就");
        ImGui.Separator();
        var state = config.Achievements;
        if (Layout.WrappedCheckbox("解锁成就时弹窗提示", state.ShowToasts, out var show))
        {
            state.ShowToasts = show;
            config.Save();
        }
        var sound = Math.Clamp(state.Sound, 0, 16);
        Layout.ItemWidth(140);
        if (ImGui.Combo("声音##achievementSound", ref sound, AchievementSoundNames, AchievementSoundNames.Length))
        {
            state.Sound = sound;
            config.Save();
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(sound == 0))
        {
            if (ImGui.Button("预览##achievementSound"))
                plugin.AchievementToastWindow.PlaySound(sound);
        }
        IconGlyph.HelpMarker("与聊天中的 <se.1> 至 <se.16> 相同，音量随游戏音效设置调整。");
    }

    private void DrawChatCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Comments, "聊天");
        ImGui.Separator();
        var sound = Math.Clamp(config.ChatSound, 0, GameSound.Count);
        Layout.ItemWidth(140);
        if (ImGui.Combo("新消息提示音##chatSound", ref sound, AchievementSoundNames, AchievementSoundNames.Length))
        {
            config.ChatSound = sound;
            config.Save();
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(sound == 0))
        {
            if (ImGui.Button("预览##chatSound"))
                GameSound.Play(sound);
        }
        IconGlyph.HelpMarker("收到聊天消息时播放，当前正在查看的对话除外。提示音对应 <se.1> 至 <se.16>，音量随游戏音效设置调整。");
    }

    private void DrawTutorialCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.GraduationCap, "引导教程");
        ImGui.Separator();
        ImGui.TextWrapped("重新播放概览教程。各模块标题栏中的问号可打开对应教程。");

        if (ImGui.Button("重新播放教程"))
            plugin.Tutorial.StartOverview(config.ResolveActiveDirection());
        IconGlyph.HelpMarker("不影响另一身份的首次使用教程。");
    }

    private void DrawTosCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.ExclamationTriangle, "自动化");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("动画、牵引、束缚和传送可自动移动角色或限制角色行动。");

        if (Layout.WrappedCheckbox("我了解我的角色可能被自动移动或限制行动", config.TosAcknowledged, out var newTos))
        {
            config.TosAcknowledged = newTos;
            config.Save();
        }
        IconGlyph.HelpMarker("启用动画、跟随 / 牵引、束缚和传送权限前必须确认。自动控制角色违反游戏规则，详见 README。");
    }

    /// Its own card: arbitrary chat on any channel is a broader surface than the general acknowledgement covers.
    private void DrawCustomChatCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Comments, "自定义聊天消息");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("自定义触发器能以你的身份向任何频道发送任意文本，其他玩家可见。");

        if (Layout.WrappedCheckbox("我了解主人可以让我发送聊天消息", config.CustomChatAcknowledged, out var newAck))
        {
            config.CustomChatAcknowledged = newAck;
            config.Save();
        }
        IconGlyph.HelpMarker("启用自定义聊天消息权限前必须确认。");
    }

    /// Its own card: this one actuates a physical device.
    private void DrawToyControlCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.BoltLightning, "玩具控制");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("主人可以操控通过 Intiface 连接的实体设备。命令有时限，使用安全词会停止所有设备。");

        if (Layout.WrappedCheckbox("我了解主人可控制我的设备，且已检查 Intiface 的安全设置", config.ToyControlAcknowledged, out var newToyAck))
        {
            config.ToyControlAcknowledged = newToyAck;
            config.Save();
        }
        IconGlyph.HelpMarker("启用玩具控制权限前必须确认。");
    }

    /// Its own card: the Sub's device firing automatically off local game state is a different risk from Owner commands.
    private void DrawToyTriggersCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Bolt, "玩具自动触发器");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("设备会根据生命值、受击、情感动作和技能等游戏事件自动响应，战斗中也会触发。使用安全词会暂停所有触发器。");

        if (Layout.WrappedCheckbox("我了解设备可能自动响应", config.ToyTriggersAcknowledged, out var newTriggerAck))
        {
            config.ToyTriggersAcknowledged = newTriggerAck;
            config.Save();
        }
        IconGlyph.HelpMarker("启用玩具控制中的任何触发规则前必须确认。");
    }

    /// Its own card: rulebook consequences fire with no click from either person.
    private void DrawRulebookCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Book, "规则手册");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("接受规则手册后，违背誓约、进入某处或主人靠近时均可自动触发相应结果。仅允许不会发送聊天消息或移动角色的操作。安全词可暂停规则手册。");

        if (Layout.WrappedCheckbox("我了解规则手册会自动执行", config.RulebookAcknowledged, out var newAck))
        {
            config.RulebookAcknowledged = newAck;
            if (!newAck)
                config.Permissions.Rulebook = false;
            config.Save();
        }
        IconGlyph.HelpMarker("启用规则手册权限前必须确认。");
    }

    /// Its own card: a cage moves the character on its own and closes the Sub's escapes until it opens.
    private void DrawCageCard(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Lock, "笼子");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("主人可将你关进已保存的笼子。角色会自动走入笼中，直到时间到或主人开笼，离开键盘也不例外。期间无法离开区域、更改 Oathbound 权限或风险确认、挣扎、使用束缚钥匙、解除束缚、对自己执行命令或停止主人的操作。只有你授权的类别能生效。紧急停止或解除配对始终可以开笼。");

        if (Layout.WrappedCheckbox("我了解开笼前无法离开笼子", config.CageAcknowledged, out var newAck))
        {
            config.CageAcknowledged = newAck;
            if (!newAck)
                config.Permissions.Cage = false;
            config.Save();
        }
        IconGlyph.HelpMarker("启用笼子权限前必须确认。自动控制角色违反游戏规则，详见 README。");
    }
}
