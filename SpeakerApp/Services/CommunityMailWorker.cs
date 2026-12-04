using System.Data;
using Microsoft.Data.SqlClient;

namespace SpeakerApp.Services;

/// <summary>
/// Sends the queued mailings, one message at a time at the pace the mail server accepts.
/// A recipient is claimed before sending: after a crash it is not sent again.
/// </summary>
public sealed class CommunityMailWorker(
    ILogger<CommunityMailWorker> logger,
    SqlConnectionFactory connections,
    SmtpEmailSender emailSender,
    IConfiguration configuration) : BackgroundService
{
    private const int FailuresBeforePause = 5;

    /// <summary>Below the Office 365 limit (about 30), leaving room for PIN and confirmation emails.</summary>
    public static int MessagesPerMinute(IConfiguration configuration) =>
        configuration.GetValue("Email:Smtp:CommunityMessagesPerMinute", 20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var perMinute = MessagesPerMinute(configuration);
        var pause = perMinute > 0 ? TimeSpan.FromMinutes(1d / perMinute) : TimeSpan.Zero;
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = TimeSpan.FromSeconds(15);
            try
            {
                if (await ClaimNextAsync(stoppingToken) is { } next)
                {
                    wait = pause;
                    try
                    {
                        // Un messaggio già iniziato si completa anche se il sito si sta fermando.
                        var message = MailContent.Compose(next.Subject, next.Body, next.Name, next.EventName);
                        await emailSender.SendNewsletterAsync(
                            next.Email, message.Subject, message.Text, message.Html, CancellationToken.None);
                        await MarkAsync(next.RecipientId, "SentAt");
                        consecutiveFailures = 0;
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Community mail: message {RecipientId} not sent.", next.RecipientId);
                        await MarkAsync(next.RecipientId, "FailedAt");
                        // Server di posta non disponibile o limite raggiunto: meglio fermarsi che bruciare la lista.
                        if (++consecutiveFailures >= FailuresBeforePause)
                        {
                            await PauseAsync(next.CampaignId);
                            consecutiveFailures = 0;
                            logger.LogError("Community mail campaign {CampaignId} paused after repeated failures.", next.CampaignId);
                        }
                    }
                }

                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Database non raggiungibile o schema non aggiornato: si riprova più tardi.
                logger.LogWarning(exception, "Community mail queue not available.");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    private sealed record Pending(long RecipientId, int CampaignId, string Email, string Name, string Subject, string Body, string EventName);

    private async Task<Pending?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        // Chi nel frattempo ha tolto il consenso o cancellato l'account viene saltato.
        await using var command = new SqlCommand("""
            -- A pooled connection may carry another isolation level, which READPAST does not accept.
            SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

            DELETE r FROM community.MailCampaignRecipients r
            INNER JOIN community.MailCampaigns c ON c.ID = r.CampaignID AND c.Status = N'Sending'
            WHERE r.ClaimedAt IS NULL AND r.UserID IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM community.Users u
                WHERE u.ID = r.UserID AND u.AllowEventsNotifications = 1 AND u.IsDeleted = 0);

            DECLARE @claimed TABLE (ID bigint, CampaignID int, UserID int, Email nvarchar(320), Name nvarchar(200));
            WITH next AS (
                SELECT TOP (1) r.* FROM community.MailCampaignRecipients r WITH (UPDLOCK, READPAST)
                INNER JOIN community.MailCampaigns c ON c.ID = r.CampaignID AND c.Status = N'Sending'
                -- Event mailings are small and urgent: they pass in front of a community mailing.
                WHERE r.ClaimedAt IS NULL ORDER BY IIF(c.Audience = N'community', 1, 0), r.ID)
            UPDATE next SET ClaimedAt = community.LocalNow()
            OUTPUT inserted.ID, inserted.CampaignID, inserted.UserID, inserted.Email, inserted.Name INTO @claimed;

            UPDATE c SET Status = N'Completed' FROM community.MailCampaigns c
            WHERE c.Status = N'Sending' AND NOT EXISTS (
                SELECT 1 FROM community.MailCampaignRecipients r WHERE r.CampaignID = c.ID AND r.ClaimedAt IS NULL);

            SELECT x.ID, x.CampaignID, COALESCE(x.Email, u.EMail),
                   COALESCE(x.Name, LTRIM(RTRIM(ISNULL(u.FirstName, N'') + N' ' + ISNULL(u.LastName, N'')))),
                   c.Subject, c.Body, ISNULL(e.Name, N'')
            FROM @claimed x
            INNER JOIN community.MailCampaigns c ON c.ID = x.CampaignID
            LEFT JOIN community.Users u ON u.ID = x.UserID
            LEFT JOIN community.Events e ON e.ID = c.EventID
            WHERE COALESCE(x.Email, u.EMail) IS NOT NULL;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new Pending(reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6))
            : null;
    }

    private async Task MarkAsync(long recipientId, string column)
    {
        await using var connection = await connections.OpenAsync();
        await using var command = new SqlCommand(
            $"UPDATE community.MailCampaignRecipients SET {column} = community.LocalNow() WHERE ID = @id;", connection);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = recipientId;
        await command.ExecuteNonQueryAsync();
    }

    private async Task PauseAsync(int campaignId)
    {
        await using var connection = await connections.OpenAsync();
        await using var command = new SqlCommand(
            "UPDATE community.MailCampaigns SET Status = N'Paused' WHERE ID = @id AND Status = N'Sending';", connection);
        command.Parameters.Add("@id", SqlDbType.Int).Value = campaignId;
        await command.ExecuteNonQueryAsync();
    }
}
