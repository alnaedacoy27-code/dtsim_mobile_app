using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// The rules for "unlock with a code" (no database here, so they can be tested).
/// The same rules and messages as the desktop (DTSIMS2 Modules/UnlockRules.vb): change both together.
/// </summary>
public static class UnlockRules
{
    public const int CodeLength = 6;
    /// <summary>A code works for 10 minutes.</summary>
    public const int ValidSeconds = 600;
    /// <summary>A new code can be asked for 2 minutes after the last one (text or email).</summary>
    public const int ResendSeconds = 120;
    /// <summary>Five wrong tries and the code stops working.</summary>
    public const int MaxTries = 5;

    public const string ChannelSms = "sms";
    public const string ChannelEmail = "email";

    public const string AskAdminMessage = "Ask the Superadmin or an administrator to unlock your account.";
    public const string NoEmailMessage = "There is no email address on this account. Ask the Superadmin or an administrator to unlock it.";
    public const string NoMobileMessage = "There is no mobile number on this account. Ask the Superadmin or an administrator to unlock it.";
    public const string SentEmailMessage = "An unlock code was sent to your email.";
    public const string SentSmsMessage = "An unlock code was sent by text to your number. It goes out from the laptop with the SMS modem; if it does not arrive, try Email me.";
    public const string NotWaitingMessage = "This account is not waiting. Log in with your password.";
    public const string TooSoonMessage = "A code was sent this way less than 2 minutes ago. Wait a little, or try the other way (text or email).";
    public const string EmailNotSetUpMessage = "Email is not set up in this system yet. Try Text me, or ask the Superadmin or an administrator.";
    public const string EmailFailedMessage = "The email could not be sent. Try Text me, or ask the Superadmin or an administrator.";
    public const string TextFailedMessage = "The text could not be sent. Try Email me, or ask the Superadmin or an administrator.";
    public const string WrongCodeMessage = "That code is not right or has expired.";
    public const string UnlockedMessage = "Your account is unlocked. Log in again.";
    public const string EmailSubject = "DARWIN TRADING unlock code";

    /// <summary>The text sent by SMS or email. The code is never written anywhere else.</summary>
    public static string CodeText(string code) =>
        "Your DARWIN TRADING unlock code is " + code + ". It expires in 10 minutes. If you did not ask for it, tell the owner.";

    /// <summary>"sms", "email" or "" when it is neither.</summary>
    public static string NormalizeChannel(string? channel)
    {
        var c = (channel ?? "").Trim().ToLowerInvariant();
        if (c == ChannelSms || c == "text") return ChannelSms;
        if (c == ChannelEmail) return ChannelEmail;
        return "";
    }

    /// <summary>A new random code of 6 digits, every one equally likely.</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static bool IsWellFormed(string? code) => Regex.IsMatch((code ?? "").Trim(), "^[0-9]{6}$");

    /// <summary>
    /// Can a new code be sent by <paramref name="channel"/>? The 2-minute wait only applies to the same way of
    /// sending: when a text does not come (no load on the modem), email can be tried at once. Null when none was sent.
    /// </summary>
    public static bool CanResend(long? secondsSinceLastSent, string? lastChannel, string channel) =>
        !secondsSinceLastSent.HasValue
        || !string.Equals(lastChannel ?? "", channel, StringComparison.Ordinal)
        || secondsSinceLastSent.Value >= ResendSeconds;

    /// <summary>Is the saved code still worth checking (not expired, tries left)?</summary>
    public static bool CodeUsable(long secondsLeft, int tries) => secondsLeft > 0 && tries < MaxTries;

    public static string SentMessage(string channel) => channel == ChannelEmail ? SentEmailMessage : SentSmsMessage;

    public static string MissingContactMessage(string channel) => channel == ChannelEmail ? NoEmailMessage : NoMobileMessage;
}
