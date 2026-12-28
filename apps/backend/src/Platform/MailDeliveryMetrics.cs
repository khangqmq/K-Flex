using Npgsql;

namespace Netflix.Platform;

public sealed class MailDeliveryMetrics(NpgsqlDataSource database)
{
    public async Task RecordAsync(bool delivered, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            UPDATE platform.mail_delivery_metrics SET total = total + 1 WHERE outcome = $1
            """);
        command.Parameters.AddWithValue(delivered ? "success" : "failure");
        await command.ExecuteNonQueryAsync(cancellation);
    }
}
