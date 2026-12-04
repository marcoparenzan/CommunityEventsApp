using System.Data;
using EventsCommon.Models;
using Microsoft.Data.SqlClient;
using SkiaSharp;

namespace SpeakerApp.Services;

public sealed record MailCampaignInfo(
    int Id, string Subject, string Body, string Audience, int? EventId, string EventName,
    string Status, DateTimeOffset CreatedAt, int Total, int Sent, int Failed);

public sealed record MailRecipientStatus(string Email, DateTimeOffset? SentAt, DateTimeOffset? FailedAt);

/// <summary>
/// Mailings: drafts, test messages, history. A queued mailing is sent in the background by
/// <see cref="CommunityMailWorker"/>, both for the whole community and for the audience of an event.
/// </summary>
public sealed class CommunityMailService(
    ILogger<CommunityMailService> logger,
    SqlConnectionFactory connections,
    SmtpEmailSender emailSender,
    IConfiguration configuration)
{
    public const string CommunityAudience = "community";
    public const int MaxTestRecipients = 5;
    public const int MaximumImageBytes = 5 * 1024 * 1024;
    private const int ImageWidth = 600;

    // Consenso attivo e account valido; è ricontrollato al momento dell'invio di ogni messaggio.
    private const string Eligible =
        "u.AllowEventsNotifications = 1 AND u.IsDeleted = 0 AND u.ToBeConfirmed = 0 AND u.EMail LIKE N'%_@_%.__%'";

    public async Task<int> CountRecipientsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand($"SELECT COUNT(*) FROM community.Users u WHERE {Eligible};", connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    /// <summary>Creates a draft, or updates it when <paramref name="draftId"/> is a draft.</summary>
    public async Task<int> SaveDraftAsync(
        int? draftId, string? subject, string? body, string audience, int? eventId, CancellationToken cancellationToken = default)
    {
        (subject, body) = Validate(subject, body);
        eventId = audience == CommunityAudience ? null : eventId;
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(draftId is null
            ? """
              INSERT INTO community.MailCampaigns (Subject, Body, Audience, EventID, Status)
              OUTPUT inserted.ID VALUES (@subject, @body, @audience, @eventId, N'Draft');
              """
            : """
              UPDATE community.MailCampaigns SET Subject = @subject, Body = @body, Audience = @audience, EventID = @eventId
              OUTPUT inserted.ID WHERE ID = @id AND Status = N'Draft';
              """, connection);
        command.Parameters.Add("@id", SqlDbType.Int).Value = (object?)draftId ?? DBNull.Value;
        command.Parameters.Add("@subject", SqlDbType.NVarChar, 200).Value = subject;
        command.Parameters.Add("@body", SqlDbType.NVarChar, -1).Value = body;
        command.Parameters.Add("@audience", SqlDbType.NVarChar, 32).Value = audience;
        command.Parameters.Add("@eventId", SqlDbType.Int).Value = (object?)eventId ?? DBNull.Value;
        return await command.ExecuteScalarAsync(cancellationToken) is int id
            ? id
            : throw new ArgumentException("La bozza non esiste più o è già stata inviata.");
    }

    public async Task DeleteDraftAsync(int draftId, CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(
            "DELETE FROM community.MailCampaigns WHERE ID = @id AND Status = N'Draft';", connection);
        command.Parameters.Add("@id", SqlDbType.Int).Value = draftId;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Puts a draft in the sending queue. <paramref name="recipients"/> is the event audience;
    /// null means the whole community.
    /// </summary>
    public async Task QueueAsync(int draftId, IReadOnlyList<MailRecipient>? recipients, CancellationToken cancellationToken = default)
    {
        if (recipients is { Count: 0 })
        {
            throw new ArgumentException("Nessun destinatario per la selezione scelta.");
        }

        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await using (var start = new SqlCommand("""
            UPDATE community.MailCampaigns SET Status = N'Sending', CreatedAt = community.LocalNow()
            WHERE ID = @id AND Status = N'Draft';
            """, connection, transaction))
        {
            start.Parameters.Add("@id", SqlDbType.Int).Value = draftId;
            if (await start.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                throw new ArgumentException("La bozza non esiste più o è già stata inviata.");
            }
        }

        if (recipients is null)
        {
            await using var command = new SqlCommand($"""
                INSERT INTO community.MailCampaignRecipients (CampaignID, UserID)
                SELECT @id, u.ID FROM community.Users u WHERE {Eligible};
                """, connection, transaction);
            command.Parameters.Add("@id", SqlDbType.Int).Value = draftId;
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                throw new ArgumentException("Nessun destinatario per la selezione scelta.");
            }
        }
        else
        {
            foreach (var recipient in recipients)
            {
                await using var command = new SqlCommand("""
                    INSERT INTO community.MailCampaignRecipients (CampaignID, UserID, Email, Name)
                    VALUES (@id, @userId, @email, @name);
                    """, connection, transaction);
                var withoutAccount = recipient.UserId is null;
                command.Parameters.Add("@id", SqlDbType.Int).Value = draftId;
                command.Parameters.Add("@userId", SqlDbType.Int).Value = (object?)recipient.UserId ?? DBNull.Value;
                command.Parameters.Add("@email", SqlDbType.NVarChar, 320).Value = withoutAccount ? recipient.Email : DBNull.Value;
                command.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = withoutAccount ? recipient.Name : DBNull.Value;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Mail campaign {CampaignId} queued.", draftId);
    }

    /// <summary>Sends the message at once to addresses typed by the author, marked as a test.</summary>
    public async Task<int> SendTestAsync(
        string? addresses, string? subject, string? body, string eventName, CancellationToken cancellationToken = default)
    {
        (subject, body) = Validate(subject, body);
        var list = (addresses ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (list.Length is 0 or > MaxTestRecipients || list.Any(address => !System.Net.Mail.MailAddress.TryCreate(address, out _)))
        {
            throw new ArgumentException($"Scrivi da 1 a {MaxTestRecipients} indirizzi validi per la prova.");
        }

        var message = MailContent.Compose(subject, body, "Nome Cognome", eventName);
        foreach (var address in list)
        {
            await emailSender.SendNewsletterAsync(address, "[PROVA] " + message.Subject, message.Text, message.Html, cancellationToken);
        }

        return list.Length;
    }

    public Task<IReadOnlyList<MailCampaignInfo>> GetDraftsAsync(CancellationToken cancellationToken = default) =>
        QueryAsync("c.Status = N'Draft'", 0, 50, cancellationToken);

    public Task<IReadOnlyList<MailCampaignInfo>> GetHistoryAsync(int skip, int take, CancellationToken cancellationToken = default) =>
        QueryAsync("c.Status <> N'Draft'", skip, take, cancellationToken);

    private async Task<IReadOnlyList<MailCampaignInfo>> QueryAsync(string filter, int skip, int take, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand($"""
            SELECT c.ID, c.Subject, c.Body, c.Audience, c.EventID, ISNULL(e.Name, N''), c.Status, c.CreatedAt,
                   totals.Total, totals.Sent, totals.Failed
            FROM community.MailCampaigns c
            LEFT JOIN community.Events e ON e.ID = c.EventID
            CROSS APPLY (SELECT COUNT(*) AS Total, COUNT(r.SentAt) AS Sent, COUNT(r.FailedAt) AS Failed
                         FROM community.MailCampaignRecipients r WHERE r.CampaignID = c.ID) totals
            WHERE {filter}
            ORDER BY c.ID DESC
            OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;
            """, connection);
        command.Parameters.Add("@skip", SqlDbType.Int).Value = skip;
        command.Parameters.Add("@take", SqlDbType.Int).Value = take;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<MailCampaignInfo>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new MailCampaignInfo(
                reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.GetString(5), reader.GetString(6),
                reader.GetDateTimeOffset(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10)));
        }

        return rows;
    }

    /// <summary>Recipients of a mailing: failed first, then still waiting, then sent.</summary>
    public async Task<IReadOnlyList<MailRecipientStatus>> GetRecipientStatusAsync(int campaignId, CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT TOP (200) COALESCE(r.Email, u.EMail, N'(utente rimosso)'), r.SentAt, r.FailedAt
            FROM community.MailCampaignRecipients r
            LEFT JOIN community.Users u ON u.ID = r.UserID
            WHERE r.CampaignID = @id
            ORDER BY IIF(r.FailedAt IS NOT NULL, 0, IIF(r.SentAt IS NULL, 1, 2)), r.ID;
            """, connection);
        command.Parameters.Add("@id", SqlDbType.Int).Value = campaignId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<MailRecipientStatus>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new MailRecipientStatus(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetDateTimeOffset(1),
                reader.IsDBNull(2) ? null : reader.GetDateTimeOffset(2)));
        }

        return rows;
    }

    /// <summary>Pauses, resumes or cancels a mailing that is not finished yet.</summary>
    public async Task SetStatusAsync(int campaignId, string status, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Mail campaign {CampaignId}: {Status}.", campaignId, status);
        await using var connection = await connections.OpenAsync(cancellationToken);
        // Resuming also queues again the messages that failed.
        await using var command = new SqlCommand("""
            UPDATE community.MailCampaigns SET Status = @status WHERE ID = @id AND Status IN (N'Sending', N'Paused');
            IF @@ROWCOUNT > 0 AND @status = N'Sending'
                UPDATE community.MailCampaignRecipients SET ClaimedAt = NULL, FailedAt = NULL
                WHERE CampaignID = @id AND FailedAt IS NOT NULL;
            """, connection);
        command.Parameters.Add("@status", SqlDbType.NVarChar, 16).Value = status;
        command.Parameters.Add("@id", SqlDbType.Int).Value = campaignId;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Stores a picture for use in mailings (reduced to the width of an email) and returns its public URL.</summary>
    public async Task<string> AddImageAsync(byte[] content, string fileName, CancellationToken cancellationToken = default)
    {
        var baseUrl = configuration["Application:PublicBaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("Configura Application:PublicBaseUrl: serve per il link delle immagini.");
        }

        using var stream = new MemoryStream(content);
        using var codec = SKCodec.Create(stream);
        var format = codec?.EncodedFormat;
        var contentType = format switch
        {
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Gif => "image/gif",
            _ => throw new ArgumentException("Usa un'immagine PNG, JPEG o GIF.")
        };
        // GIF is left as it is, so an animation survives.
        if (format != SKEncodedImageFormat.Gif && codec!.Info.Width > ImageWidth)
        {
            using var source = SKBitmap.Decode(content) ?? throw new ArgumentException("Immagine non leggibile.");
            var size = new SKImageInfo(ImageWidth, Math.Max(1, source.Height * ImageWidth / source.Width));
            using var resized = source.Resize(size, new SKSamplingOptions(SKCubicResampler.Mitchell))
                ?? throw new ArgumentException("Immagine non leggibile.");
            using var encoded = resized.Encode(format!.Value, 85);
            content = encoded.ToArray();
        }

        var name = Path.GetFileName(fileName);
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            INSERT INTO community.MediaAssets (FileName, ContentType, Content, IsMailImage)
            OUTPUT inserted.ID VALUES (@name, @type, @content, 1);
            """, connection);
        command.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name.Length > 255 ? name[^255..] : name;
        command.Parameters.Add("@type", SqlDbType.NVarChar, 100).Value = contentType;
        command.Parameters.Add("@content", SqlDbType.VarBinary, -1).Value = content;
        var id = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        return new Uri(new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/"), $"media/{id}").AbsoluteUri;
    }

    private static (string Subject, string Body) Validate(string? subject, string? body)
    {
        subject = (subject ?? string.Empty).Trim();
        body = MailContent.Clean(body);
        if (subject.Length is 0 or > 200)
        {
            throw new ArgumentException("L'oggetto è obbligatorio e non può superare 200 caratteri.");
        }

        return body.Length is 0 or > 20_000
            ? throw new ArgumentException("Il messaggio è obbligatorio e non può superare 20.000 caratteri, formattazione compresa.")
            : (subject, body);
    }
}
