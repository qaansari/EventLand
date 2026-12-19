namespace EventLand.Domain.Entities;

using EventLand.Domain.Common;
using EventLand.Domain.Exceptions;
using EventLand.Domain.Services;

/// <summary>
/// Represents a specific show slot/timing for an event (e.g. Matinee, Evening Show, Day 1, Day 2).
/// Uses 4-digit integer ID scheme.
/// </summary>
public class EventShow : BaseEntity
{
    public int EventId { get; set; }
    public Event Event { get; set; } = null!;

    public string ShowTitle { get; set; } = string.Empty;
    public DateTimeOffset StartTimeUtc { get; set; }
    public DateTimeOffset EndTimeUtc { get; set; }

    public bool IsClosed { get; set; } = false;
    public bool IsExpired { get; set; } = false;

    // Navigation — Ticket Tiers available for this specific show
    public ICollection<TicketTier> TicketTiers { get; set; } = new List<TicketTier>();

    public void EnsureNotExpired(string trigger = "Modify")
    {
        if (IsExpired)
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(EventShow),
                fromState: "Expired",
                toState: "Expired",
                trigger: trigger,
                message: $"Show '{ShowTitle}' is expired and cannot be reopened or modified.");
        }
    }

    // Behavior Methods
    public void CloseShow()
    {
        EnsureNotExpired(nameof(CloseShow));
        IsClosed = true;
    }

    public void ReopenShow(DateTimeOffset? now = null)
    {
        EnsureNotExpired(nameof(ReopenShow));
        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (ExpirationPolicy.CanExpireShow(this, currentTime))
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(EventShow),
                fromState: IsClosed ? "Closed" : "Concluded",
                toState: "Open",
                trigger: nameof(ReopenShow),
                message: $"Show '{ShowTitle}' has already concluded and cannot be reopened.");
        }

        IsClosed = false;
    }

    public void ExpireShow(DateTimeOffset? now = null)
    {
        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (IsExpired)
            return;

        if (!ExpirationPolicy.CanExpireShow(this, currentTime))
        {
            var effectiveEnd = ExpirationPolicy.GetEffectiveEnd(this);
            throw new InvalidStateTransitionException(
                entityName: nameof(EventShow),
                fromState: IsClosed ? "Closed" : "Open",
                toState: "Expired",
                trigger: nameof(ExpireShow),
                message: $"Show '{ShowTitle}' cannot be marked expired before its scheduled date/time ({effectiveEnd:O}).");
        }

        IsExpired = true;
        IsClosed = true;
    }
}
