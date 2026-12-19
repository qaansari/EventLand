namespace EventLand.Domain.Entities;

using EventLand.Domain.Common;
using EventLand.Domain.Enums;
using EventLand.Domain.Exceptions;
using EventLand.Domain.Services;

/// <summary>
/// Core event entity.
/// </summary>
public class Event : BaseEntity
{
    public string Title { get; set; } = string.Empty;
    public EventStatus Status { get; set; } = EventStatus.Live;
    public bool IsFeatured { get; set; } = false;
    public bool IsPublished { get; set; } = true;

    // Location FKs
    public int CountryId { get; set; }
    public Country Country { get; set; } = null!;

    public int CityId { get; set; }
    public City City { get; set; } = null!;

    public int VenueId { get; set; }
    public Venue Venue { get; set; } = null!;

    public int? AuditoriumId { get; set; }
    public Auditorium? Auditorium { get; set; }

    // Structured dates
    public DateTimeOffset StartDateUtc { get; set; }
    public DateTimeOffset EndDateUtc { get; set; }

    // Pricing summary
    public string PriceRange { get; set; } = string.Empty;
    public decimal StartingPrice { get; set; }
    public TicketingType TicketingType { get; set; } = TicketingType.Categorized;

    // Media & display
    public string Banner { get; set; } = string.Empty;
    public string? SeatChartUrl { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? ScarcityText { get; set; }

    // House Rules, Amenities & Specifications
    public string EventType { get; set; } = "Event"; // Workshop, Event
    public string AttractionsOrActivities { get; set; } = "X";
    public string VenueEnvironment { get; set; } = "Indoor"; // Indoor, Outdoor, Both
    public string? DressCode { get; set; }
    public bool FoodDrinksAvailable { get; set; } = false;
    public bool FoodDrinksIncluded { get; set; } = false;
    public bool PetsAllowed { get; set; } = false;
    public bool ParkingAvailable { get; set; } = false;
    public bool ValetAvailable { get; set; } = false;
    public string SeatingArrangement { get; set; } = "Seating"; // Seating, Standing, or custom
    public bool WheelchairAccessible { get; set; } = false;

    // Restrictions & Policies (JSON serialized array strings)
    public string AudienceRestrictions { get; set; } = "[]";
    public string FoodDrinksRestrictions { get; set; } = "[]";
    public string SmokingRestrictions { get; set; } = "[]";

    // Ticket Flexibility Policies
    public string TicketNameChangeAllowed { get; set; } = "Yes"; // Yes, No, Other
    public string TicketNamePolicy { get; set; } = "Only the person whose name is on the ticket can use the ticket";
    public string TicketDaysInterchangeable { get; set; } = "No"; // Yes, No, Not Applicable, Other

    // Organizer (FK)
    public int OrganizerId { get; set; }
    public Organizer Organizer { get; set; } = null!;

    // Navigation collections
    public ICollection<EventShow> Shows { get; set; } = new List<EventShow>();
    public ICollection<TicketTier> TicketTiers { get; set; } = new List<TicketTier>();
    public ICollection<SeatingZone> SeatingZones { get; set; } = new List<SeatingZone>();
    public ICollection<Booking> Bookings { get; set; } = new List<Booking>();
    public ICollection<EventTag> EventTags { get; set; } = new List<EventTag>();

    // Behavior & State Management Methods
    public void CloseEvent()
    {
        EnsureNotExpired(DateTimeOffset.UtcNow, nameof(CloseEvent));
        Status = EventStatus.Closed;
    }

    public void ReopenEvent(DateTimeOffset? now = null)
    {
        var currentTime = now ?? DateTimeOffset.UtcNow;
        EnsureNotExpired(currentTime, nameof(ReopenEvent));
        if (ExpirationPolicy.CanExpireEvent(this, currentTime))
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(Event),
                fromState: Status.ToString(),
                toState: nameof(EventStatus.Live),
                trigger: nameof(ReopenEvent),
                message: $"Event '{Title}' has already concluded and cannot be reopened.");
        }
        Status = EventStatus.Live;
    }

    public void Publish()
    {
        EnsureNotExpired(DateTimeOffset.UtcNow, "Publish");
        IsPublished = true;
    }

    public void Unpublish()
    {
        EnsureNotExpired(DateTimeOffset.UtcNow, "Unpublish");
        IsPublished = false;
    }

    public void EnsureNotExpired(DateTimeOffset now, string trigger = "Modify")
    {
        if (Status == EventStatus.Expired)
        {
            throw new InvalidStateTransitionException(
                entityName: nameof(Event),
                fromState: nameof(EventStatus.Expired),
                toState: nameof(EventStatus.Expired),
                trigger: trigger,
                message: $"Event '{Title}' is expired and cannot be reopened or modified.");
        }
    }

    public void ExpireEvent(DateTimeOffset? now = null)
    {
        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (Status == EventStatus.Expired)
            return;

        if (!ExpirationPolicy.CanExpireEvent(this, currentTime))
        {
            var effectiveEnd = ExpirationPolicy.GetEffectiveEnd(this);
            throw new InvalidStateTransitionException(
                entityName: nameof(Event),
                fromState: Status.ToString(),
                toState: nameof(EventStatus.Expired),
                trigger: "ExpireEvent",
                message: $"Event '{Title}' cannot be marked expired before its scheduled end time ({effectiveEnd:O}).");
        }

        Status = EventStatus.Expired;
    }

    public void RecomputeDynamicStatus(double sellingFastThreshold = 0.8)
    {
        RecomputeDynamicStatus(TicketTiers, sellingFastThreshold);
    }

    public void RecomputeDynamicStatus(IEnumerable<TicketTier>? tiers, double sellingFastThreshold = 0.8)
    {
        // Preserve intentional administrative, terminal, or pre-launch statuses
        if (Status == EventStatus.Closed || Status == EventStatus.Upcoming || Status == EventStatus.Expired)
            return;

        var candidateTiers = (tiers ?? TicketTiers)?.Where(t => !t.IsDeleted).ToList();
        if (candidateTiers == null || candidateTiers.Count == 0)
            return;

        var totalAvailable = candidateTiers.Sum(t => t.AvailableQuantity);
        var totalSold = candidateTiers.Sum(t => t.SoldCount);

        if (totalAvailable <= 0 || totalSold >= totalAvailable || candidateTiers.All(t => t.EffectiveStatus == TicketTierStatus.SoldOut))
        {
            Status = EventStatus.SoldOut;
            return;
        }

        if (totalAvailable > 0 && ((double)totalSold / totalAvailable) >= sellingFastThreshold)
        {
            Status = EventStatus.SellingFast;
            return;
        }

        Status = EventStatus.Live;
    }
}
