using System.Text.Json;

namespace AppleMusicDesktop.Models;

public sealed class BridgeCommandEnvelope
{
    public required string Id { get; init; }
    public string Type => "command";
    public required string Action { get; init; }
    public object? Payload { get; init; }
}

public sealed class BridgeErrorInfo
{
    public string Code { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class BridgeResponseEnvelope
{
    public string Id { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public bool Ok { get; init; }
    public JsonElement? Data { get; init; }
    public BridgeErrorInfo? Error { get; init; }
}

public sealed class BridgeEventEnvelope
{
    public string Type { get; init; } = string.Empty;
    public string EventName { get; init; } = string.Empty;
    public JsonElement? Payload { get; init; }
}

public sealed record YouTubeUserProfile(
    string ChannelId,
    string DisplayName,
    string CustomHandle);

public sealed record YouTubeBridgeStateEvent(
    string State,
    string VideoId,
    double PositionSeconds,
    double DurationSeconds);

public sealed record YouTubeBridgePositionEvent(
    string VideoId,
    double PositionSeconds,
    double DurationSeconds);

public enum AuthSessionState
{
    Unconfigured,
    ApiKeyReady,
    NeedsUserAuth,
    Authorizing,
    Authorized,
    Expired,
    Error
}
