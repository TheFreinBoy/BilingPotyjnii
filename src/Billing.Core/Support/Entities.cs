namespace Billing.Core.Support;

public enum TicketType { Billing = 0, Technical = 1, Tariff = 2, Other = 3 }

public enum TicketStatus { New = 0, InProgress = 1, Escalated = 2, Resolved = 3, Rejected = 4 }

public class Ticket
{
    public int Id { get; set; }
    public int SubscriberId { get; set; }
    public int CreatedById { get; set; }
    public int? AssigneeId { get; set; }
    public TicketType Type { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public TicketStatus Status { get; set; }
    /// <summary>1 — перша лінія підтримки, 2 — ескальовано адміністратору.</summary>
    public int Level { get; set; } = 1;
    public string? Resolution { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public List<TicketComment> Comments { get; set; } = [];

    public bool IsClosed => Status is TicketStatus.Resolved or TicketStatus.Rejected;
}

public class TicketComment
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public int? AuthorId { get; set; }
    public string AuthorName { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Внутрішній коментар не бачить абонент.</summary>
    public bool IsInternal { get; set; }
    public DateTime CreatedAt { get; set; }
}
