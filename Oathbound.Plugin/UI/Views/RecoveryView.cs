using System;
using System.Numerics;
using System.Threading;
using Oathbound.Plugin.Relay;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

public sealed class RecoveryView
{
    private readonly Plugin plugin;
    private bool revealed;
    private bool confirmingRegenerate;
    private string restoreInput = "";
    private bool restoring;
    private bool needsReplaceConfirm;
    private StatusMessage? restoreMessage;

    public RecoveryView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var backup = plugin.BackupService;
        IconGlyph.Text(FontAwesomeIcon.Key, "恢复码");
        ImGui.Separator();
        ImGui.TextWrapped("重装或更换电脑后可用此码恢复配对，请妥善保存。");
        ImGui.Spacing();

        if (backup.HasCode)
        {
            var code = backup.GetFormattedCode();
            if (code is null)
            {
                Status.Line(StatusKind.Error, "无法在此电脑上读取恢复码，请在下方重新生成。");
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(revealed ? code : "****-****-****-****-****-****-**");
                ImGui.SameLine();
                if (ImGui.Button(revealed ? "隐藏##recoveryReveal" : "显示##recoveryReveal"))
                    revealed = !revealed;
                ImGui.SameLine();
                if (ImGui.Button("复制##recoveryCopy"))
                    ImGui.SetClipboardText(code);
            }

            if (backup.LastError is { Length: > 0 } error)
                Status.Line(StatusKind.Error, error);
            else if (backup.IsUpToDate && backup.LastUploadAt is { } at)
                Status.Line(StatusKind.Ok, $"备份已是最新（保存于 {TimeText.Date(at)}）。");
            else if (backup.WaitingForPairing)
                IconGlyph.WrappedDisabled("首次配对后将保存备份。");
            else
                IconGlyph.WrappedDisabled("正在更新备份…");

            using (ImRaii.Disabled(confirmingRegenerate))
            {
                if (ImGui.Button("重新生成恢复码"))
                    confirmingRegenerate = true;
            }
            if (confirmingRegenerate)
            {
                Status.Line(StatusKind.Caution, "当前恢复码将失效，系统将显示新码。继续吗？");
                if (ConfirmDelete.DestructiveButton("重新生成##recoveryRegenerateConfirm"))
                {
                    backup.Regenerate();
                    confirmingRegenerate = false;
                    revealed = true;
                }
                ImGui.SameLine();
                if (ImGui.Button("取消##recoveryRegenerateCancel"))
                    confirmingRegenerate = false;
            }
        }
        else
        {
            IconGlyph.WrappedDisabled("首次配对成功后即可获得恢复码。");
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("使用恢复码还原");
        Layout.ItemWidth(300);
        ImGui.InputTextWithHint("##restoreCode", "XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XX", ref restoreInput, 48);
        ImGui.SameLine();
        using (ImRaii.Disabled(restoring || restoreInput.Trim().Length == 0))
        {
            if (ImGui.Button(restoring ? "恢复中…" : "恢复"))
                StartRestore(replaceConfirmed: false);
        }
        IconGlyph.HelpMarker("恢复你的身份和配对。请勿在两台电脑上使用同一恢复码。");

        if (needsReplaceConfirm)
        {
            Status.Line(StatusKind.Caution, "当前安装已使用其他身份配对。恢复将覆盖这些配对，原伙伴需在对方客户端解除配对。仍要恢复吗？");
            if (ConfirmDelete.DestructiveButton("仍要恢复##restoreReplace"))
                StartRestore(replaceConfirmed: true);
            ImGui.SameLine();
            if (ImGui.Button("取消##restoreReplaceCancel"))
                needsReplaceConfirm = false;
        }
        Status.Line(restoreMessage);

        ImGui.Spacing();
        IconGlyph.WrappedDisabled("恢复码与设备密钥采用相同的保护方式。Wine 下无法提供实际保护，请妥善保管此电脑上的配置文件夹。");
    }

    private void StartRestore(bool replaceConfirmed)
    {
        restoring = true;
        needsReplaceConfirm = false;
        restoreMessage = null;
        var typed = restoreInput;
        Plugin.FireAndForget(RestoreAsync(typed, replaceConfirmed));
    }

    private async System.Threading.Tasks.Task RestoreAsync(string typed, bool replaceConfirmed)
    {
        try
        {
            var (outcome, restored, dropped) = await plugin.BackupService.RestoreAsync(typed, replaceConfirmed, CancellationToken.None);
            switch (outcome)
            {
                case RestoreOutcome.Restored:
                    restoreInput = "";
                    restoreMessage = StatusMessage.Ok(dropped > 0
                        ? $"已恢复 {restored} 个配对，另有 {dropped} 个配对已在你离线期间结束，已移除。"
                        : $"已恢复 {restored} 个配对。");
                    break;
                case RestoreOutcome.NeedsConfirmation:
                    needsReplaceConfirm = true;
                    restoreMessage = null;
                    break;
                case RestoreOutcome.InvalidCode:
                    restoreMessage = StatusMessage.Error("恢复码格式错误，应为 26 位字母和数字。");
                    break;
                case RestoreOutcome.NotFound:
                    restoreMessage = StatusMessage.Error("未找到此恢复码对应的备份。");
                    break;
                default:
                    restoreMessage = StatusMessage.Error(plugin.BackupService.LastError ?? "恢复失败。");
                    break;
            }
        }
        finally
        {
            restoring = false;
        }
    }
}

/// Opens by itself until the player confirms they saved the code.
public sealed class RecoveryCodeWindow : Window
{
    private readonly Plugin plugin;

    public RecoveryCodeWindow(Plugin plugin) : base("保存恢复码###OathboundRecoveryCode")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 0), MaximumSize = new Vector2(560, 400) };
    }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        var code = plugin.BackupService.GetFormattedCode();
        using (Section.Begin("recoveryCodeDialog"))
        {
            ImGui.TextWrapped("重装或更换电脑后可用此码恢复配对。请将它保存在密码管理器等安全位置。");
            ImGui.Spacing();
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                ImGui.TextUnformatted(code ?? "（不可用）");
            ImGui.SameLine();
            if (code is not null && ImGui.Button("复制##recoveryDialogCopy"))
                ImGui.SetClipboardText(code);
            ImGui.Spacing();
            IconGlyph.WrappedDisabled("随时可在「设置 > 身份与配对 > 恢复码」中再次查看。");
        }

        using var primary = Theme.PushPrimaryButton();
        if (ImGui.Button("我已保存"))
        {
            plugin.BackupService.AcknowledgeCode();
            IsOpen = false;
        }
    }

    /// Closing counts as seen; the code stays available in Settings.
    public override void OnClose()
    {
        if (!plugin.Configuration.Recovery.CodeAcknowledged)
            plugin.BackupService.AcknowledgeCode();
    }
}
