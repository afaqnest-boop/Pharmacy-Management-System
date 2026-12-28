namespace Pharmacy.Core.Notifications;

/// <summary>Which notifications a user also wants as Windows notifications. Everything stays in the notification center.</summary>
public enum DesktopAlertLevel
{
    /// <summary>Critical and warning. Information and success never leave the program.</summary>
    Important,
    CriticalOnly,
    Off
}

/// <param name="NotificationId">Null for a summary of several notifications, which leads to the notification center.</param>
public sealed record DesktopAlert(NotificationSeverity Severity, string Title, string Message, string? NotificationId);

public static class DesktopAlertRules
{
    /// <summary>More new notifications than this at once are shown as one summary.</summary>
    public const int MaxSeparateAlerts = 3;

    /// <summary>Warnings wait this long after the previous alert; critical ones do not.</summary>
    public static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(30);

    /// <summary>Least severe level to show now, or null when nothing may be shown.</summary>
    public static NotificationSeverity? Threshold(
        DesktopAlertLevel level, TimeSpan sinceLastAlert, TimeSpan warningInterval) => level switch
    {
        DesktopAlertLevel.Off => null,
        DesktopAlertLevel.Important when sinceLastAlert >= warningInterval => NotificationSeverity.Warning,
        _ => NotificationSeverity.Critical
    };

    public static IReadOnlyList<DesktopAlert> Compose(IReadOnlyList<Notification> fresh)
    {
        if (fresh.Count <= MaxSeparateAlerts)
            return fresh.Select(n => new DesktopAlert(n.Severity, n.Title, n.Message, n.Id)).ToList();

        var critical = fresh.Count(n => n.Severity == NotificationSeverity.Critical);
        var first = fresh.MinBy(n => n.Severity)!;
        return
        [
            new DesktopAlert(first.Severity, $"لديك {fresh.Count} إشعارًا جديدًا",
                (critical > 0 ? $"عدد الحرجة: {critical}. " : "") + "منها: " + first.Title, null)
        ];
    }
}
