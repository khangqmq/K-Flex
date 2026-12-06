using System;

namespace Netflix.Modules.Identity.Models;

internal sealed class RefreshToken
{
    public required Guid Id { get; init; }
    public required Guid FamilyId { get; init; }
    public required byte[] TokenHash { get; init; }
    public required DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset? UsedAt { get; init; }
}
