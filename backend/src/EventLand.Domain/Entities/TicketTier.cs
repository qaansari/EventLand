namespace EventLand.Domain.Entities;

using EventLand.Domain.Common;
using EventLand.Domain.Enums;
using EventLand.Domain.Exceptions;
using EventLand.Domain.Services;

/// <summary>
/// A ticket tier (e.g. Standard, VIP, Gold) belonging to a specific event.
/// Uses 4-digit integer ID scheme.
/// </summary>
public class TicketTier : BaseEntity
{
    public int EventId { get; set; }
    public Event Event { get; set; } = null!;

    public int? EventShowId { get; set; }
    public EventShow? EventShow { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string? RowRange { get; set; }

    // Inventory
    public int AvailableQuantity { get; set; } = 100;
    public int SoldCount { get; set; } = 0;

    // Status: Available, SoldOut, Closed
    public TicketTierStatus Status { get; set; } = TicketTierStatus.Available;

    public AvailabilityResult EffectiveAvailability =>
        AvailabilityPolicy.Evaluate(Event, EventShow, this, DateTimeOffset.UtcNow);

    public TicketTierStatus EffectiveStatus
    {
        get
        {
            if (Status == TicketTierStatus.Expired || ExpirationPolicy.IsTierExpired(this, Event, EventShow, DateTimeOffset.UtcNow))
                return TicketTierStatus.Expired;

            var result = EffectiveAvailability;
            return result.Status switch
            {
                AvailabilityStatus.Bookable => TicketTierStatus.Available,
                AvailabilityStatus.SoldOut => TicketTierStatus.SoldOut,
                _ => TicketTierStatus.Closed
            };
        }
    }

    public void EnsureNotExpired(string trigger = "Modify")
    {
        if (Status == TicketTierStatus.Expired)
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(TicketTier),
                fromState: nameof(TicketTierStatus.Expired),
                toState: nameof(TicketTierStatus.Expired),
                trigger: trigger,
                message: $"Ticket tier '{Name}' is expired and cannot be reopened or modified.");
        }
    }

    public void CloseTier()
    {
        EnsureNotExpired(nameof(CloseTier));
        Status = TicketTierStatus.Closed;
    }

    public void ReopenTier()
    {
        EnsureNotExpired(nameof(ReopenTier));
        Status = SoldCount >= AvailableQuantity
            ? TicketTierStatus.SoldOut
            : TicketTierStatus.Available;
    }

    public void ExpireTier(Event? ev = null, EventShow? show = null, DateTimeOffset? now = null)
    {
        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (Status == TicketTierStatus.Expired)
            return;

        if (!ExpirationPolicy.CanExpireTier(this, ev, show, currentTime))
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(TicketTier),
                fromState: Status.ToString(),
                toState: nameof(TicketTierStatus.Expired),
                trigger: nameof(ExpireTier),
                message: $"Ticket tier '{Name}' cannot be marked expired before its show or event date/time.");
        }

        Status = TicketTierStatus.Expired;
    }

    public void SetStatus(TicketTierStatus targetStatus, Event? ev = null, EventShow? show = null, DateTimeOffset? now = null)
    {
        EnsureNotExpired(nameof(SetStatus));

        if (targetStatus == TicketTierStatus.Expired)
        {
            ExpireTier(ev, show, now);
            return;
        }

        if (targetStatus == TicketTierStatus.Available && SoldCount >= AvailableQuantity)
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(TicketTier),
                fromState: Status.ToString(),
                toState: targetStatus.ToString(),
                trigger: nameof(SetStatus));
        }

        Status = targetStatus;
    }

    public void RecomputeAvailability()
    {
        if (Status == TicketTierStatus.Closed || Status == TicketTierStatus.Expired)
            return;

        Status = SoldCount >= AvailableQuantity
            ? TicketTierStatus.SoldOut
            : TicketTierStatus.Available;
    }

    // Purchase limits
    public int MaxPerOrder { get; set; } = 10;

    // Display order
    public int SortOrder { get; set; } = 0;

    // Navigation
    public ICollection<Booking> Bookings { get; set; } = new List<Booking>();
}
