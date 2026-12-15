namespace Billing.Core.Administration;

/// <summary>Запис журналу подій (аудит). Лише додається, ніколи не редагується.</summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public int? ActorId { get; set; }
    public string ActorName { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string? EntityId { get; set; }
    public string Details { get; set; } = "";
}

public enum Severity { Info = 0, Warning = 1, Critical = 2 }

/// <summary>Подія моніторингу (помилка оплати, БД, інтеграції) — FR 1.3.5.</summary>
public class MonitoringEvent
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public Severity Severity { get; set; }
    public string Source { get; set; } = "";
    public string Message { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTime? AcknowledgedAt { get; set; }
    public string? AcknowledgedBy { get; set; }
}
