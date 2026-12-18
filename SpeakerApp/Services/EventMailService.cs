using System.Data;
using Microsoft.Data.SqlClient;
using EventsCommon.Models;

namespace SpeakerApp.Services;

public sealed class EventMailService(SqlConnectionFactory connections)
{
    public static readonly IReadOnlyList<(string Key, string Label)> Audiences =
    [
        ("all", "Utenti registrati"),
        ("awaiting", "Utenti non confermati"),
        ("registered", "Utenti confermati"),
        ("lactose", "Utenti intolleranti al lattosio"),
        ("checkedin", "Con check-in effettuato"),
        ("notcheckedin", "Confermati senza check-in"),
        ("speakers", "Speaker dell'evento"),
        ("unregistered", "Community non iscritta all'evento")
    ];

    public async Task<IReadOnlyList<MailRecipient>> GetRecipientsAsync(
        int eventId,
        string audience,
        CancellationToken cancellationToken = default)
    {
        string sql;
        if (audience == "speakers")
        {
            sql = """
                SELECT DISTINCT account.EMail,
                       LTRIM(RTRIM(ISNULL(account.FirstName, N'') + N' ' + ISNULL(account.LastName, N''))), CAST(NULL AS int)
                FROM community.EventSpeakers sp
                INNER JOIN community.Speakers account ON account.ID = sp.SpeakerID
                WHERE sp.EventID = @eventId AND account.EMail LIKE N'%_@_%.__%'
                ORDER BY account.EMail;
                """;
        }
        else if (audience == "unregistered")
        {
            // The community (with consent) minus whoever already has a live registration for the event:
            // someone who cancelled can be invited again.
            sql = """
                SELECT users.EMail,
                       LTRIM(RTRIM(ISNULL(users.FirstName, N'') + N' ' + ISNULL(users.LastName, N''))), users.ID
                FROM community.Users users
                WHERE users.AllowEventsNotifications = 1 AND users.IsDeleted = 0 AND users.ToBeConfirmed = 0
                  AND users.EMail LIKE N'%_@_%.__%'
                  AND NOT EXISTS (SELECT 1 FROM community.UserEventRegistration registration
                                  WHERE registration.UserID = users.ID AND registration.EventID = @eventId
                                    AND registration.Status <> N'Cancelled')
                ORDER BY users.EMail;
                """;
        }
        else
        {
            var filter = audience switch
            {
                "all" => "registration.Status <> N'Cancelled'",
                "registered" => "registration.Status = N'Registered'",
                "lactose" => "registration.Status <> N'Cancelled' AND registration.LactoseIntolerant = 1",
                "checkedin" => "registration.Status = N'Registered' AND registration.CheckedInAt IS NOT NULL",
                "notcheckedin" => "registration.Status = N'Registered' AND registration.CheckedInAt IS NULL",
                "awaiting" => "registration.Status = N'AwaitingConfirmation'",
                _ => throw new ArgumentException("Destinatari non validi.", nameof(audience))
            };
            sql = $"""
                SELECT DISTINCT users.EMail,
                       LTRIM(RTRIM(ISNULL(users.FirstName, N'') + N' ' + ISNULL(users.LastName, N''))), users.ID
                FROM community.UserEventRegistration registration
                INNER JOIN community.Users users ON users.ID = registration.UserID
                WHERE registration.EventID = @eventId AND {filter}
                  AND users.EMail LIKE N'%_@_%.__%'
                  AND users.IsDeleted = 0
                  AND users.AllowEventsNotifications = 1
                ORDER BY users.EMail;
                """;
        }

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@eventId", SqlDbType.Int).Value = eventId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var recipients = new List<MailRecipient>();
        while (await reader.ReadAsync(cancellationToken))
        {
            recipients.Add(new MailRecipient(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt32(2)));
        }

        return recipients;
    }
}
