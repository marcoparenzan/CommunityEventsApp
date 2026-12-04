using System.Text.Json.Serialization;

namespace EventsCommon.Models;

public sealed class SessionizeAllResponse
{
    [JsonPropertyName("sessions")]
    public List<SessionizeAllSession> Sessions { get; set; } = [];

    [JsonPropertyName("speakers")]
    public List<SessionizeAllSpeaker> Speakers { get; set; } = [];

    [JsonPropertyName("rooms")]
    public List<SessionizeAllRoom> Rooms { get; set; } = [];
}

public sealed class SessionizeAllSession
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("startsAt")]
    public DateTime? StartsAt { get; set; }

    [JsonPropertyName("endsAt")]
    public DateTime? EndsAt { get; set; }

    [JsonPropertyName("isServiceSession")]
    public bool IsServiceSession { get; set; }

    [JsonPropertyName("isPlenumSession")]
    public bool IsPlenumSession { get; set; }

    [JsonPropertyName("speakers")]
    public List<string> Speakers { get; set; } = [];

    [JsonPropertyName("roomId")]
    public long? RoomId { get; set; }
}

public sealed class SessionizeAllSpeaker
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("fullName")]
    public string FullName { get; set; } = string.Empty;
}

public sealed class SessionizeAllRoom
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// One day of Sessionize's GridSmart view. It is needed because view/All leaves out the service sessions
/// (registration, keynote, coffee break...), which only appear in the schedule grid.
/// </summary>
public sealed class SessionizeGridDay
{
    [JsonPropertyName("rooms")]
    public List<SessionizeGridRoom> Rooms { get; set; } = [];
}

public sealed class SessionizeGridRoom
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("sessions")]
    public List<SessionizeGridSession> Sessions { get; set; } = [];
}

public sealed class SessionizeGridSession
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("startsAt")]
    public DateTime? StartsAt { get; set; }

    [JsonPropertyName("endsAt")]
    public DateTime? EndsAt { get; set; }

    [JsonPropertyName("isServiceSession")]
    public bool IsServiceSession { get; set; }

    [JsonPropertyName("isPlenumSession")]
    public bool IsPlenumSession { get; set; }

    [JsonPropertyName("roomId")]
    public long? RoomId { get; set; }
}
