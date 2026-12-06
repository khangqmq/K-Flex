using System;
using System.Text.Json;

namespace Netflix.Platform.Jobs.Models;

internal sealed class Job
{
    public required Guid Id { get; init; }
    public required string Kind { get; init; }
    public required JsonElement Payload { get; init; }
    public required string DedupKey { get; init; }
    public required string State { get; init; }
    public required DateTimeOffset AvailableAt { get; init; }
    public required int Attempts { get; init; }
    public required int MaxAttempts { get; init; }
    public Guid? LeaseToken { get; init; }
    public DateTimeOffset? LeaseUntil { get; init; }
    public string? LastErrorCode { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
}
