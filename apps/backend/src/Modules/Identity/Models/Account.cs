using System;

namespace Netflix.Modules.Identity.Models;

internal sealed class Account
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required string NormalizedEmail { get; init; }
    public required string PasswordHash { get; init; }
    public required string Role { get; init; }
    public DateTimeOffset? EmailVerifiedAt { get; init; }
    public DateTimeOffset? DeletionRequestedAt { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
