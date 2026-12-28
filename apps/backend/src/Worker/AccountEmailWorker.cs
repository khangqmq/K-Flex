using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netflix.Modules.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Netflix.Worker;

internal sealed record AccountEmailSettings(string Host, int Port, MailAddress Sender, Uri Origin, bool StartTls,
    NetworkCredential? Credentials)
{
    public static AccountEmailSettings FromConfiguration(IConfiguration configuration)
    {
        var host = configuration["Mail:Host"]!.Trim();
        if (!int.TryParse(configuration["Mail:Port"], out var port) || port is < 1 or > 65535 ||
            !MailAddress.TryCreate(configuration["Mail:From"], out var sender) ||
            !Uri.TryCreate(configuration["Mail:PublicOrigin"], UriKind.Absolute, out var origin) ||
            (origin.Scheme != "https" && !(origin.Scheme == "http" && origin.IsLoopback)) ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 ||
            origin.UserInfo.Length != 0)
        {
            throw new InvalidOperationException("Set a valid mail port, sender, and public site origin.");
        }
        var tls = configuration.GetValue<bool>("Mail:StartTls");
        var username = configuration["Mail:Username"];
        var password = configuration["Mail:Password"];
        if (host != "mailpit" && !tls ||
            (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password)) &&
            (!tls || string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password)))
        {
            throw new InvalidOperationException("Remote SMTP requires STARTTLS. Configure both credentials when authenticating.");
        }
        return new(host, port, sender, origin, tls, string.IsNullOrEmpty(username) ? null : new(username, password));
    }
}

internal sealed class AccountEmailWorker(NpgsqlDataSource postgres, AccountEmailSettings settings,
    ILogger<AccountEmailWorker> logger) : BackgroundService
{
    private sealed record Job(Guid Id, Guid Lease, Guid? Account, string Purpose);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (await Claim(stoppingToken) is not { } job)
                    continue;
                var token = AccountToken.Create();
                var address = job.Account is { } account ? await Issue(job, account, AccountToken.Hash(token)!, stoppingToken) : null;
                if (address is not null && !await Renew(job, stoppingToken))
                    continue;
                var delivered = address is null ? (bool?)null : await Send(job, address, token, stoppingToken);
                await Finish(job, delivered, stoppingToken);
            }
            catch (NpgsqlException error)
            {
                logger.LogWarning("Account email queue database error ({ErrorType})", error.GetType().Name);
            }
        }
    }

    private async Task<Job?> Claim(CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("SELECT id, account_id, purpose FROM identity.api_claim_account_email($1)");
        var lease = Guid.NewGuid();
        command.Parameters.AddWithValue(lease);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        if (!await reader.ReadAsync(cancellation))
            return null;
        return new(reader.GetGuid(0), lease, reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2));
    }

    private async Task<string?> Issue(Job job, Guid account, byte[] hash, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("SELECT identity.api_issue_account_email_token($1, $2, $3, $4, $5, $6)");
        command.Parameters.AddWithValue(job.Id);
        command.Parameters.AddWithValue(job.Lease);
        command.Parameters.AddWithValue(account);
        command.Parameters.AddWithValue(job.Purpose);
        command.Parameters.AddWithValue(hash);
        command.Parameters.AddWithValue(job.Purpose == AccountEmailStore.Verify ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(30));
        return await command.ExecuteScalarAsync(cancellation) as string;
    }

    private async Task<bool> Renew(Job job, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("SELECT platform.api_renew_account_email($1, $2)");
        command.Parameters.AddWithValue(job.Id);
        command.Parameters.AddWithValue(job.Lease);
        return await command.ExecuteScalarAsync(cancellation) is true;
    }

    private async Task<bool> Send(Job job, string address, string token, CancellationToken cancellation)
    {
        var verification = job.Purpose == AccountEmailStore.Verify;
        var subject = verification ? "Verify your K-Flex email" : "Reset your K-Flex password";
        var path = verification ? "/verify-email" : "/reset-password";
        var duration = verification ? "24 hours" : "30 minutes";
        var link = new Uri(settings.Origin, path + "#" + token);
        try
        {
            using var message = new MailMessage(settings.Sender, new MailAddress(address))
            {
                Subject = subject,
                Body = $"{subject}\n\n{link}\n\nThis link expires in {duration}. If you did not request it, ignore this email."
            };
            using var smtp = new SmtpClient(settings.Host, settings.Port)
            {
                EnableSsl = settings.StartTls,
                Credentials = settings.Credentials
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await smtp.SendMailAsync(message, timeout.Token);
            return true;
        }
        catch (Exception error) when (error is SmtpException or FormatException ||
            error is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            logger.LogWarning("Account email job {JobId} delivery failed ({ErrorType})", job.Id, error.GetType().Name);
            return false;
        }
    }

    private async Task Finish(Job job, bool? delivered, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("SELECT platform.api_finish_account_email($1, $2, $3)");
        command.Parameters.AddWithValue(job.Id);
        command.Parameters.AddWithValue(job.Lease);
        command.Parameters.AddWithValue(NpgsqlDbType.Boolean, (object?)delivered ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellation);
    }
}
