using System;
using System.Threading;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace Oathbound.Plugin.UI;

/// All state lives in CodePairingService; this only draws it.
public sealed class CodePairingView
{
    private readonly Plugin plugin;
    private string codeInput = "";
    private bool inviteAsOwnerSide = true;
    private bool busy;
    private string? localError;

    public CodePairingView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw(PluginConfig config)
    {
        var service = plugin.CodePairingService;
        ImGui.TextWrapped("生成配对码并分享给对方，或输入对方给你的配对码。双方无需同时在线。");
        ImGui.Spacing();

        DrawOutgoing(config, service);
        ImGui.Spacing();
        DrawIncoming(config, service);

        foreach (var accepted in service.Accepted)
            Status.Line(StatusKind.Caution, $"等待 {accepted.PeerName}@{accepted.PeerWorld} 确认，对方下次上线时即可完成配对（{TimeText.Left(accepted.ExpiresAt)}）。");

        if ((localError ?? service.LastError) is { Length: > 0 } error)
            Status.Line(StatusKind.Error, error);
        if (service.Notice is { Length: > 0 } notice)
        {
            Layout.TextWithActions(notice, Layout.ActionsWidth("确定"), t => Status.Inline(StatusKind.Caution, t));
            if (ImGui.Button("确定##codePairingNotice"))
                service.DismissNotice();
        }
    }

    private void DrawOutgoing(PluginConfig config, CodePairingService service)
    {
        if (service.Outgoing is not { } outgoing)
        {
            if (config.Role == PluginRole.Switch)
            {
                if (ImGui.RadioButton("对方是我的服从者##codeDirection", inviteAsOwnerSide)) inviteAsOwnerSide = true;
                ImGui.SameLine();
                if (ImGui.RadioButton("对方是我的主人##codeDirection", !inviteAsOwnerSide)) inviteAsOwnerSide = false;
            }
            using (ImRaii.Disabled(busy))
            {
                if (ImGui.Button(busy ? "正在创建…" : "生成配对码"))
                    CreateCode(config);
            }
            IconGlyph.HelpMarker("配对码仅限使用一次，7 天内有效。配对前需要你确认对方身份。");
            return;
        }

        var theyWillBe = outgoing.Direction == PairingDirection.OwnerSide ? "你的服从者" : "你的主人";
        var formatted = PairingCodes.Format(outgoing.Code);
        ImGui.TextUnformatted($"你的配对码（对方将成为{theyWillBe}）：");
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            ImGui.TextUnformatted(formatted);
        ImGui.SameLine();
        if (ImGui.Button("复制##pairingCode"))
            ImGui.SetClipboardText(formatted);

        if (outgoing.Status == "needs-confirm")
        {
            Status.Line(StatusKind.Caution, $"{outgoing.PeerName}@{outgoing.PeerWorld} 输入了你的配对码，申请成为{theyWillBe}。确认与此人配对吗？");
            using (ImRaii.Disabled(busy))
            {
                if (ImGui.Button("确认##codeConfirm"))
                    Run(ct => service.ConfirmAsync(outgoing, ct));
                ImGui.SameLine();
                if (ImGui.Button("拒绝##codeReject"))
                    Run(ct => service.RejectAsync(outgoing, ct));
            }
            IconGlyph.HelpMarker("如果对方不是你邀请的人，请拒绝。配对码会立即失效，双方不会配对。");
            return;
        }

        IconGlyph.WrappedDisabled($"等待对方输入配对码，{TimeText.Left(outgoing.ExpiresAt)}。届时需要你确认对方身份。");
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button("取消配对码##codeCancel"))
                Run(service.CancelOutgoingAsync);
        }
    }

    private void DrawIncoming(PluginConfig config, CodePairingService service)
    {
        if (service.Preview is { } preview)
        {
            var asWhat = preview.OwnDirection == PairingDirection.SubSide ? "对方的服从者" : "对方的主人";
            Status.Line(StatusKind.Caution, $"{preview.Inviter.Name}@{preview.Inviter.World} 邀请你成为{asWhat}。");
            using (ImRaii.Disabled(busy))
            {
                if (ImGui.Button("接受##codeAccept"))
                {
                    if (CodePairingService.CurrentCharacter(config.TriggerPhrase) is { } self)
                        Run(ct => service.AcceptPreviewAsync(self, ct));
                    else
                        localError = "请先登录角色。";
                }
                ImGui.SameLine();
                if (ImGui.Button("拒绝##codeDecline"))
                    service.DeclinePreview();
            }
            IconGlyph.HelpMarker("将向对方发送你的角色名和所在服务器。对方确认后配对生效。");
            return;
        }

        Layout.ItemWidth(220);
        ImGui.InputTextWithHint("##pairingCodeInput", "K7QM-3XRP-9DTA-WV2E", ref codeInput, 32);
        ImGui.SameLine();
        using (ImRaii.Disabled(busy || codeInput.Trim().Length == 0))
        {
            if (ImGui.Button("输入配对码"))
            {
                var typed = codeInput;
                Run(async ct =>
                {
                    if (await service.LookupAsync(typed, ct))
                        codeInput = "";
                });
            }
        }
        IconGlyph.HelpMarker("粘贴或输入对方提供的配对码。你可先查看邀请人的身份再决定是否接受。");
    }

    private void CreateCode(PluginConfig config)
    {
        var direction = config.Role switch
        {
            PluginRole.Owner => PairingDirection.OwnerSide,
            PluginRole.Sub => PairingDirection.SubSide,
            _ => inviteAsOwnerSide ? PairingDirection.OwnerSide : PairingDirection.SubSide,
        };
        if (CodePairingService.CurrentCharacter(config.TriggerPhrase) is not { } self)
        {
            localError = "请先登录角色。";
            return;
        }
        Run(ct => plugin.CodePairingService.CreateCodeAsync(direction, self, ct));
    }

    private void Run(Func<CancellationToken, System.Threading.Tasks.Task> action)
    {
        busy = true;
        localError = null;
        Plugin.FireAndForget(RunAsync(action));
    }

    private async System.Threading.Tasks.Task RunAsync(Func<CancellationToken, System.Threading.Tasks.Task> action)
    {
        try
        {
            await action(CancellationToken.None);
        }
        finally
        {
            busy = false;
        }
    }
}
