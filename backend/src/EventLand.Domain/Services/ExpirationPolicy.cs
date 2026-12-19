namespace EventLand.Domain.Services;

using System;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;

/// <summary>
/// Pure domain policy governing expiration eligibility and immutability
/// across Events, EventShows, and TicketTiers.
/// </summary>
public static class ExpirationPolicy
{
    public static DateTimeOffset GetEffectiveEnd(Event ev) =>
        ev.EndDateUtc != default ? ev.EndDateUtc : ev.StartDateUtc;

    public static DateTimeOffset GetEffectiveEnd(EventShow show) =>
        show.EndTimeUtc != default ? show.EndTimeUtc : show.StartTimeUtc;

    public static bool CanExpireEvent(Event ev, DateTimeOffset now)
    {
        var end = GetEffectiveEnd(ev);
        return end != default && now >= end;
    }

    public static bool CanExpireShow(EventShow show, DateTimeOffset now)
    {
        var end = GetEffectiveEnd(show);
        return end != default && now >= end;
    }

    public static bool CanExpireTier(TicketTier tier, Event? ev, EventShow? show, DateTimeOffset now)
    {
        var targetShow = show ?? tier.EventShow;
        if (targetShow != null)
        {
            return CanExpireShow(targetShow, now);
        }

        var targetEvent = ev ?? tier.Event;
        if (targetEvent != null)
        {
            return CanExpireEvent(targetEvent, now);
        }

        return false;
    }

    public static bool IsEventExpired(Event ev, DateTimeOffset now) =>
        ev.Status == EventStatus.Expired || CanExpireEvent(ev, now);

    public static bool IsShowExpired(EventShow show, DateTimeOffset now) =>
        show.IsExpired || CanExpireShow(show, now);

    public static bool IsTierExpired(TicketTier tier, Event? ev, EventShow? show, DateTimeOffset now)
    {
        if (tier.Status == TicketTierStatus.Expired) return true;
        var targetShow = show ?? tier.EventShow;
        if (targetShow != null && IsShowExpired(targetShow, now)) return true;
        var targetEvent = ev ?? tier.Event;
        return targetEvent != null && IsEventExpired(targetEvent, now);
    }
}
