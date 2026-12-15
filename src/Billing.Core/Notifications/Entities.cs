namespace Billing.Core.Notifications;

public enum NotificationChannel { InApp = 0, Sms = 1, Push = 2, Email = 3 }

/// <summary>Сповіщення: запис центру сповіщень (InApp) або журнал відправлених SMS/Push/e-mail.</summary>
public class Notification
{
    public int Id { get; set; }
    public int? UserId { get; set; }
    public string? Recipient { get; set; }
    public NotificationChannel Channel { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
