using System.Net;
using System.Net.Mail;
using System.Text.Json.Nodes;

namespace LabTrack.Setup;

/// <summary>
/// The Server's weekly compliance reminder emails: the "Email" section of appsettings.Production.json.
/// Optional: a Server without it runs normally and just doesn't send reminders.
/// </summary>
internal record EmailSettings(string Address, string AppPassword, string FromName, string SendDay, int SendHour, string? CountMissedFrom)
{
    public const string Host = "smtp.gmail.com";
    public const int Port = 587;
    public const string DefaultFromName = "LabTrack · Laboratory Management Office";
    public static readonly string[] Days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    /// <summary>Checks the values typed in Setup and returns them cleaned up.</summary>
    public static EmailSettings Create(string address, string appPassword, string fromName, string sendDay, int sendHour, string? countMissedFrom)
    {
        address = address.Trim();
        if (!MailAddress.TryCreate(address, out _))
            throw new InvalidOperationException("Enter the Gmail address the reminders are sent from, for example labtrack.office@gmail.com.");
        // Gmail shows app passwords in groups of four ("abcd efgh ijkl mnop"); the spaces are not part of it.
        appPassword = appPassword.Replace(" ", "");
        if (appPassword.Length == 0)
            throw new InvalidOperationException("Enter the Gmail app password. It is made in the Google account under Security → App passwords.");
        if (!Days.Contains(sendDay)) throw new InvalidOperationException("Choose the day the reminders go out.");
        countMissedFrom = string.IsNullOrWhiteSpace(countMissedFrom) ? null : countMissedFrom.Trim();
        if (countMissedFrom is not null && !DateOnly.TryParseExact(countMissedFrom, "yyyy-MM-dd", out _))
            throw new InvalidOperationException("Write the \"count missed classes from\" date as yyyy-MM-dd, for example 2026-11-23, or leave it empty.");
        return new EmailSettings(address, appPassword, string.IsNullOrWhiteSpace(fromName) ? DefaultFromName : fromName.Trim(),
            sendDay, sendHour, countMissedFrom);
    }

    public JsonObject ToJson() => new()
    {
        ["Host"] = Host,
        ["Port"] = Port,
        ["UserName"] = Address,
        ["AppPassword"] = AppPassword,
        ["FromName"] = FromName,
        ["SendDay"] = SendDay,
        ["SendHour"] = SendHour,
        ["CountMissedFrom"] = CountMissedFrom,
    };

    public static EmailSettings? FromJson(JsonNode? node)
    {
        if (node is not JsonObject email) return null;
        var address = email["UserName"]?.GetValue<string>() ?? "";
        var password = email["AppPassword"]?.GetValue<string>() ?? "";
        if (address.Length == 0 || password.Length == 0) return null;
        var day = email["SendDay"]?.GetValue<string>();
        return new EmailSettings(address, password, email["FromName"]?.GetValue<string>() ?? DefaultFromName,
            Days.Contains(day) ? day! : "Monday", email["SendHour"]?.GetValue<int>() ?? 7, email["CountMissedFrom"]?.GetValue<string>());
    }

    /// <summary>Sends a short message to the sender's own address, the same way the Server sends reminders.</summary>
    public async Task SendTestAsync()
    {
        using var client = new SmtpClient(Host, Port)
        {
            EnableSsl = true, // STARTTLS on port 587, as the Server does
            Credentials = new NetworkCredential(Address, AppPassword),
            Timeout = 20_000,
        };
        using var message = new MailMessage(new MailAddress(Address, FromName), new MailAddress(Address))
        {
            Subject = "LabTrack test email",
            Body = "This is a test from LabTrack Setup. The Server can send the weekly compliance reminders from this address.",
        };
        try { await client.SendMailAsync(message); }
        catch (SmtpException error)
        {
            throw new InvalidOperationException("The test email was not sent. Check the Gmail address and app password, and that this PC can reach the internet."
                + Environment.NewLine + error.Message, error);
        }
    }
}

internal static partial class Deployment
{
    /// <summary>The email settings of the installed Server, or null when it has none.</summary>
    public static EmailSettings? ReadEmail()
    {
        var path = Path.Combine(Root(MachineRole.Server), ConfigFile);
        if (!File.Exists(path)) return null;
        try { return EmailSettings.FromJson(JsonNode.Parse(File.ReadAllText(path))?["Email"]); }
        catch (Exception) { return null; }
    }

    /// <summary>Saves new email settings on the installed Server and restarts it. The old settings come back if it doesn't start.</summary>
    public static Task<Installation> SaveEmailAsync(EmailSettings email, IProgress<string> progress) =>
        ReconfigureAsync(MachineRole.Server, progress, HealthCheck.Update, (current, settings) =>
        {
            settings["Email"] = email.ToJson();
            return current;
        });

    /// <summary>Removes the email settings from the installed Server, so it stops sending reminders.</summary>
    public static Task<Installation> RemoveEmailAsync(IProgress<string> progress) =>
        ReconfigureAsync(MachineRole.Server, progress, HealthCheck.Update, (current, settings) =>
        {
            settings.Remove("Email");
            return current;
        });
}
