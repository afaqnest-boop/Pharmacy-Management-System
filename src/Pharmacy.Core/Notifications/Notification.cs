namespace Pharmacy.Core.Notifications;

/// <summary>Lower value = more severe; the number is stored and used for ordering.</summary>
public enum NotificationSeverity
{
    Critical = 0,
    Warning = 1,
    Information = 2,
    Success = 3
}

public static class NotificationStates
{
    public const string Active = "Active";
    public const string Resolved = "Resolved";
}

/// <summary>One occurrence of a problem or event. A problem that comes back after it was resolved gets a new row.</summary>
public sealed class Notification
{
    public string Id { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public NotificationSeverity Severity { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string State { get; set; } = NotificationStates.Active;
    public string RaisedAtUtc { get; set; } = string.Empty;
    public string? ResolvedAtUtc { get; set; }
    /// <summary>Read by the user the list was loaded for. Reading never resolves the problem.</summary>
    public bool IsRead { get; set; }
}

/// <summary>A condition that holds right now, before it is matched with the stored notifications.</summary>
/// <param name="ActorUserId">Who did it. A new notification starts as read for them: they already know. Not stored.</param>
public sealed record NotificationCandidate(
    string Type,
    string EntityId,
    NotificationSeverity Severity,
    string Title,
    string Message,
    string? ActorUserId = null);

/// <summary>Null filters mean "all".</summary>
public sealed record NotificationQuery(
    string? State = null,
    bool UnreadOnly = false,
    NotificationSeverity? Severity = null,
    string? Category = null,
    DateTime? LocalFrom = null,
    DateTime? LocalTo = null);

/// <summary>What the header shows for one user: the counter and the latest active notifications.</summary>
public sealed record NotificationSnapshot(string UserId, int UnreadCount, IReadOnlyList<Notification> Recent);
