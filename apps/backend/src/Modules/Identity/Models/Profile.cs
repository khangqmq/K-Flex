using System;

namespace Netflix.Modules.Identity.Models;

internal sealed class Profile
{
    public required Guid Id { get; init; }
    public required Guid AccountId { get; init; }
    public required string Name { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
