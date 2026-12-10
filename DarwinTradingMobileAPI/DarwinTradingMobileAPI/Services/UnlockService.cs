using System.Net;
using System.Net.Mail;
using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Unlock with a code from the phone app: the same as the desktop's UnlockService.vb (same table, same messages,
/// same audit actions). SMS goes into sms_queue (the laptop with the modem sends it); email goes out right away
/// through the shop's email account saved in the settings table (smtp_*).
/// </summary>
public class UnlockService
{
    private readonly string _connectionString;
    private readonly ILogger<UnlockService> _logger;

    public UnlockService(IConfiguration configuration, ILogger<UnlockService> logger)
    {
        _logger = logger;
        _connectionString = configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException("Database connection string is missing.");
    }

    public record UnlockResult(bool Ok, string Message);

    private const string NotSetUp = "the shop's email is not set up (Utilities > Devices > Email on the desktop)";

    public UnlockResult RequestCode(string? username, string? channel)
    {
        var ch = UnlockRules.NormalizeChannel(channel);
        var name = (username ?? "").Trim();
        if (ch.Length == 0 || name.Length == 0) return new(false, UnlockRules.AskAdminMessage);

        try
        {
            using var c = new MySqlConnection(_connectionString);
            c.Open();

            int userId;
            string realName, target, lastChannel;
            long? since;
            using (var cmd = new MySqlCommand("""
                SELECT u.id, u.username, u.role, u.is_active, u.is_locked, u.contact_number, u.email,
                       COALESCE(u.locked_until > NOW(), 0) AS waiting,
                       TIMESTAMPDIFF(SECOND, uc.sent_at, NOW()) AS since_sent, uc.channel AS last_channel
                FROM users u LEFT JOIN unlock_codes uc ON uc.user_id = u.id
                WHERE u.username = @u
                """, c))
            {
                cmd.Parameters.AddWithValue("@u", name);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return new(false, UnlockRules.AskAdminMessage);

                userId = Convert.ToInt32(r["id"]);
                realName = r["username"].ToString()!;
                bool isSuper = r["role"].ToString()!.Trim().Equals("superadmin", StringComparison.OrdinalIgnoreCase);
                bool active = Convert.ToInt32(r["is_active"]) != 0;
                bool adminLocked = Convert.ToInt32(r["is_locked"]) != 0;
                // disabled or locked by an administrator: only an administrator can open it again
                if (!active || (!isSuper && adminLocked)) return new(false, UnlockRules.AskAdminMessage);
                if (Convert.ToInt32(r["waiting"]) == 0) return new(false, UnlockRules.NotWaitingMessage);

                var col = ch == UnlockRules.ChannelEmail ? "email" : "contact_number";
                target = r[col] is DBNull ? "" : r[col].ToString()!.Trim();
                since = r["since_sent"] is DBNull ? null : Convert.ToInt64(r["since_sent"]);
                lastChannel = r["last_channel"] is DBNull ? "" : r["last_channel"].ToString()!;
            }

            if (target.Length == 0) return new(false, UnlockRules.MissingContactMessage(ch));
            if (!UnlockRules.CanResend(since, lastChannel, ch)) return new(false, UnlockRules.TooSoonMessage);

            var code = UnlockRules.NewCode();
            Exec(c, $"""
                INSERT INTO unlock_codes (user_id, code_hash, expires_at, tries, sent_at, channel)
                VALUES (@id, @h, DATE_ADD(NOW(), INTERVAL {UnlockRules.ValidSeconds} SECOND), 0, NOW(), @ch)
                ON DUPLICATE KEY UPDATE code_hash = VALUES(code_hash), expires_at = VALUES(expires_at),
                                        tries = 0, sent_at = VALUES(sent_at), channel = VALUES(channel)
                """, ("@id", userId), ("@h", PasswordHasher.Hash(code)), ("@ch", ch));

            var text = UnlockRules.CodeText(code);
            if (ch == UnlockRules.ChannelEmail)
            {
                var err = SendMail(c, target, UnlockRules.EmailSubject, text);
                if (err.Length > 0)
                {
                    Audit(c, userId, realName, "UNLOCK_CODE_FAILED", "Could not email an unlock code: " + err);
                    Exec(c, "DELETE FROM unlock_codes WHERE user_id = @id", ("@id", userId));
                    return new(false, err == NotSetUp ? UnlockRules.EmailNotSetUpMessage : UnlockRules.EmailFailedMessage);
                }
            }
            else
            {
                // exactly as the desktop's SmsService.QueueSms: the laptop with the modem sends it
                Exec(c, "INSERT INTO sms_queue (phone_number, message, status) VALUES (@p, @m, 'Pending')",
                    ("@p", target), ("@m", text));
            }

            Audit(c, userId, realName, "UNLOCK_CODE_SENT",
                "Unlock code sent by " + (ch == UnlockRules.ChannelEmail ? "email" : "text") + " to '" + realName + "'");
            return new(true, UnlockRules.SentMessage(ch));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unlock code request failed");
            return new(false, "Unable to connect to the database.");
        }
    }

    public UnlockResult ConfirmCode(string? username, string? code)
    {
        var name = (username ?? "").Trim();
        var typed = (code ?? "").Trim();
        try
        {
            using var c = new MySqlConnection(_connectionString);
            c.Open();

            int userId, tries;
            string realName, hash;
            long secsLeft;
            using (var cmd = new MySqlCommand("""
                SELECT u.id, u.username, uc.code_hash, uc.tries, TIMESTAMPDIFF(SECOND, NOW(), uc.expires_at) AS secs_left
                FROM users u JOIN unlock_codes uc ON uc.user_id = u.id WHERE u.username = @u
                """, c))
            {
                cmd.Parameters.AddWithValue("@u", name);
                using var r = cmd.ExecuteReader();
                if (!r.Read())
                {
                    Thread.Sleep(500);
                    return new(false, UnlockRules.WrongCodeMessage);
                }
                userId = Convert.ToInt32(r["id"]);
                realName = r["username"].ToString()!;
                hash = r["code_hash"].ToString()!;
                tries = Convert.ToInt32(r["tries"]);
                secsLeft = Convert.ToInt64(r["secs_left"]);
            }
            if (!UnlockRules.CodeUsable(secsLeft, tries)) return new(false, UnlockRules.WrongCodeMessage);

            // count this try first, in one statement, so two tries at the same moment cannot get past the limit
            var counted = Exec(c,
                $"UPDATE unlock_codes SET tries = tries + 1 WHERE user_id = @id AND tries < {UnlockRules.MaxTries} AND expires_at > NOW()",
                ("@id", userId));
            if (counted != 1) return new(false, UnlockRules.WrongCodeMessage);

            if (!UnlockRules.IsWellFormed(typed) || !PasswordHasher.Verify(typed, hash))
            {
                Audit(c, userId, realName, "UNLOCK_CODE_WRONG", "Wrong unlock code for '" + realName + "'");
                Thread.Sleep(500);
                return new(false, UnlockRules.WrongCodeMessage);
            }

            Exec(c, "UPDATE users SET failed_attempts = 0, locked_until = NULL WHERE id = @id", ("@id", userId));
            Exec(c, "DELETE FROM unlock_codes WHERE user_id = @id", ("@id", userId));
            Audit(c, userId, realName, "UNLOCKED_BY_CODE",
                "'" + realName + "' ended the wrong-password wait with an unlock code");
            return new(true, UnlockRules.UnlockedMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unlock code check failed");
            return new(false, "Unable to connect to the database.");
        }
    }

    /// <summary>"" when sent; otherwise why not (never contains the password).</summary>
    private static string SendMail(MySqlConnection c, string to, string subject, string body)
    {
        var s = new Dictionary<string, string>();
        using (var cmd = new MySqlCommand(
            "SELECT setting_key, setting_value FROM settings WHERE setting_key LIKE 'smtp\\_%'", c))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                s[r.GetString(0)] = r["setting_value"] is DBNull ? "" : r["setting_value"].ToString()!.Trim();
        }
        string Get(string k) => s.TryGetValue(k, out var v) ? v : "";

        var host = Get("smtp_host");
        var from = Get("smtp_from");
        if (host.Length == 0 || from.Length == 0) return NotSetUp;
        if (!int.TryParse(Get("smtp_port"), out var port) || port < 1 || port > 65535) port = 587;

        var user = Get("smtp_user");
        try
        {
            using var msg = new MailMessage(new MailAddress(from, "DARWIN TRADING"), new MailAddress(to)) { Subject = subject, Body = body };
#pragma warning disable SYSLIB0014 // SmtpClient is enough for one short email through the shop's own account
            using var client = new SmtpClient(host, port)
            {
                EnableSsl = Get("smtp_ssl") != "0",
                Timeout = 20000,
                DeliveryMethod = SmtpDeliveryMethod.Network
            };
#pragma warning restore SYSLIB0014
            if (user.Length > 0)
            {
                client.UseDefaultCredentials = false;
                client.Credentials = new NetworkCredential(user, Get("smtp_password"));
            }
            client.Send(msg);
            return "";
        }
        catch (Exception ex)
        {
            // "Failure sending mail." only means "see the inner error": keep every reason (never the password)
            var parts = new List<string>();
            for (var e = ex; e != null; e = e.InnerException)
                if (!string.IsNullOrWhiteSpace(e.Message) && !parts.Contains(e.Message.Trim())) parts.Add(e.Message.Trim());
            var why = string.Join(" > ", parts);
            // Gmail answers "535 5.7.8 Username and Password not accepted" and closes the line; .NET only reports the closing
            if (user.Length > 0 && (why.Contains("5.7.8") || why.Contains("net_io_connectionclosed")))
                return "the mail server did not accept the sign-in name and app password (" + why + ")";
            return why;
        }
    }

    private static int Exec(MySqlConnection c, string sql, params (string, object)[] p)
    {
        using var cmd = new MySqlCommand(sql, c);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return cmd.ExecuteNonQuery();
    }

    private static void Audit(MySqlConnection c, int userId, string username, string action, string description)
    {
        try
        {
            Exec(c, """
                INSERT INTO audit_trail (user_id, username, action, module, description, device_name)
                VALUES (@uid, @u, @a, 'Login', @d, 'Mobile API')
                """, ("@uid", userId), ("@u", username), ("@a", action), ("@d", description));
            ChangeSignal.Send(c, "audit_trail");
        }
        catch
        {
            // audit logging must not break the request
        }
    }
}
