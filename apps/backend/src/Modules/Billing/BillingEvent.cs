using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Netflix.Modules.Billing;

public sealed record BillingEvent(string Id, string Type, string Reference)
{
    public static BillingEvent? Verify(ReadOnlyMemory<byte> body, string signature, string secret, DateTimeOffset now)
    {
        string? timestamp = null;
        var hashes = new List<string>();
        if (signature.Length is < 1 or > 4096)
            return null;
        foreach (var part in signature.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("t=", StringComparison.Ordinal))
            {
                if (timestamp is not null)
                    return null;
                timestamp = part[2..];
            }
            else if (part.StartsWith("v1=", StringComparison.Ordinal) && part.Length == 67)
                hashes.Add(part[3..]);
        }

        var seconds = now.ToUnixTimeSeconds();
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var received) ||
            received < seconds - 300 || received > seconds + 300 || hashes.Count == 0)
            return null;

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.ASCII.GetBytes(timestamp + "."));
        hmac.AppendData(body.Span);
        var expected = hmac.GetHashAndReset();
        Span<byte> candidate = stackalloc byte[32];
        var valid = false;
        foreach (var hash in hashes)
        {
            if (Convert.FromHexString(hash, candidate, out _, out var count) == System.Buffers.OperationStatus.Done &&
                count == candidate.Length)
                valid |= CryptographicOperations.FixedTimeEquals(candidate, expected);
        }
        if (!valid)
            return null;

        try
        {
            using var document = JsonDocument.Parse(body);
            var payload = document.RootElement;
            return payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("livemode", out var mode) && mode.ValueKind == JsonValueKind.False &&
                Field(payload, "id") is { } id && StripeBillingProvider.ValidId(id, "evt_") &&
                Field(payload, "type") is { Length: > 0 and <= 100 } type &&
                type.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_') &&
                payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("object", out var value) && Field(value, "id") is { Length: > 0 and <= 120 } reference &&
                reference.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
                ? new(id, type, reference) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Field(JsonElement source, string property) => source.ValueKind == JsonValueKind.Object &&
        source.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
