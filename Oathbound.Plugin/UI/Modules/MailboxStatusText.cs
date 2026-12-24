using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.UI;

/// Local wording for the mailbox status codes; only the codes ever cross the relay.
public static class MailboxStatusText
{
    /// Why the receiving plugin couldn't take an item, after "{who}'s plugin couldn't read it: ".
    public static string Reject(string? code) => code switch
    {
        MailboxStatusCodes.VerifyFailed => "未通过验证",
        MailboxStatusCodes.DecryptFailed => "无法解密",
        MailboxStatusCodes.ImportFailed => "内容无法使用",
        MailboxStatusCodes.NeedsUpdate => "对方需要更新插件才能读取",
        MailboxStatusCodes.Stale => "已有较新版本",
        MailboxStatusCodes.KeyLost => "接收时丢失",
        _ => "未知问题",
    };

    /// Why this plugin couldn't take an item, after "couldn't be read: ".
    public static string OwnFailure(string? code) => code switch
    {
        MailboxStatusCodes.VerifyFailed => "未通过验证",
        MailboxStatusCodes.DecryptFailed => "无法解密",
        MailboxStatusCodes.ImportFailed => "内容无法使用",
        MailboxStatusCodes.NeedsUpdate => "你需要更新插件才能读取",
        MailboxStatusCodes.Stale => "已收到较新版本",
        MailboxStatusCodes.KeyLost => "接收时丢失",
        _ => "未知问题",
    };

    /// A sender's can't-send status, as "{who}'s plugin ...".
    public static string SenderProblem(string? code, string what) => code switch
    {
        MailboxStatusCodes.NotScanned => $"尚未扫描，暂无可发送的{what}",
        MailboxStatusCodes.KeyUnverified => "无法验证你的插件密钥",
        MailboxStatusCodes.TooLarge => $"{what} 过大，无法发送",
        MailboxStatusCodes.ExportFailed => $"无法生成{what}",
        MailboxStatusCodes.UploadFailed => $"无法上传{what}，正在重试",
        _ => $"暂时无法发送{what}",
    };

    public static bool IsProblem(string? code) => code is not null && code != MailboxStatusCodes.Ok;
}
