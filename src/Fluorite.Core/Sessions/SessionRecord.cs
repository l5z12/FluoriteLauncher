using System.Text.Json.Serialization;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Logging;
using Fluorite.Core.Platform;

namespace Fluorite.Core.Sessions;

public enum SessionState
{
    Running,
    Exited,
    Stopped,
    Crashed,
    Failed,
    Cancelled,
}

/// <summary>Persisted metadata for a game session so Fluorite can reattach to running games and remember finished ones.</summary>
public sealed class SessionRecord
{
    public int FormatVersion { get; set; } = 1;
    public required string Id { get; set; }
    public int Number { get; set; }
    public required string InstanceId { get; set; }
    public required string InstanceDirectory { get; set; }
    public string? PlayerName { get; set; }
    public string? AccountId { get; set; }
    public SessionState State { get; set; }
    public bool SharedFolder { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int? ExitCode { get; set; }
    public bool StoppedByUser { get; set; }
    public bool LaunchFailed { get; set; }
    public long PlayTimeTicks { get; set; }
    public string? StatusText { get; set; }
    public bool StatsRecorded { get; set; }

    // Live process reattach metadata.
    public int? ProcessId { get; set; }
    public long? ProcessCreationTimeTicks { get; set; }
    public string? ArgumentFile { get; set; }

    // Diagnostics and crash analysis context (never stores raw secrets).
    public string? VersionId { get; set; }
    public int? JavaMajor { get; set; }
    public CpuArch JavaArch { get; set; }
    public string? JavaDescription { get; set; }
    public int? RequiredJavaMajor { get; set; }
    public string? RedactedLaunchCommand { get; set; }
    public CrashAnalysis? Diagnosis { get; set; }

    [JsonIgnore]
    public bool IsRunning => State == SessionState.Running;

    [JsonIgnore]
    public TimeSpan PlayTime
    {
        get => TimeSpan.FromTicks(Math.Max(0, PlayTimeTicks));
        set => PlayTimeTicks = Math.Max(0, value.Ticks);
    }
}

/// <summary>Which session windows and session page were open when Fluorite closed.</summary>
public sealed class SessionUiState
{
    public List<string> OpenWindowSessionIds { get; set; } = [];
    public string? ActivePageSessionId { get; set; }
}

/// <summary>Compact single-line JSON serializer for streaming JSONL session log entries.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    WriteIndented = false)]
[JsonSerializable(typeof(GameLogEntry))]
internal sealed partial class SessionLogJsonContext : JsonSerializerContext;
