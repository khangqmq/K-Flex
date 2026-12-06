using System;
using System.Text.Json;

namespace Netflix.Modules.Identity.Models;

internal sealed class AuditLogEntry
{
    public required Guid Id { get; init; }
    public Guid? AccountId { get; init; }
    public required string EventType { get; init; }
    public string? EventKey { get; init; }
    public required JsonElement Details { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
