using System;

namespace Netflix.Modules.Identity.Models;

internal sealed class EmailToken
{
    public required Guid Id { get; init; }
    public required Guid AccountId { get; init; }
    public required string Purpose { get; init; }
    public required byte[] TokenHash { get; init; }
    public required short KeyVersion { get; init; }
    public required DateTimeOffset IssuedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? UsedAt { get; init; }
}
