namespace EventLand.UnitTests.Domain;

using System;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;
using EventLand.Domain.Exceptions;
using EventLand.Domain.Services;
using FluentAssertions;
using Xunit;

public class ExpirationPolicyTests
{
    [Fact]
    public void ExpireShow_BeforeShowEndTime_ThrowsInvalidStateTransition()
    {
        var showEnd = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var show = new EventShow
        {
            ShowTitle = "Evening Show",
            StartTimeUtc = showEnd.AddHours(-3),
            EndTimeUtc = showEnd
        };

        var beforeEnd = showEnd.AddMinutes(-1);

        ExpirationPolicy.CanExpireShow(show, beforeEnd).Should().BeFalse();
        var act = () => show.ExpireShow(beforeEnd);
        act.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void ExpireShow_AtOrAfterShowEndTime_MarksExpiredAndIsImmutable()
    {
        var showEnd = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var show = new EventShow
        {
            ShowTitle = "Evening Show",
            StartTimeUtc = showEnd.AddHours(-3),
            EndTimeUtc = showEnd
        };

        ExpirationPolicy.CanExpireShow(show, showEnd).Should().BeTrue();
        show.ExpireShow(showEnd);

        show.IsExpired.Should().BeTrue();
        show.IsClosed.Should().BeTrue();

        var reopenAct = () => show.ReopenShow(showEnd.AddMinutes(5));
        reopenAct.Should().Throw<InvalidStateTransitionException>();

        var closeAct = () => show.CloseShow();
        closeAct.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void ExpireTier_BeforeLinkedShowDateTime_ThrowsInvalidStateTransition()
    {
        var showEnd = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var ev = new Event
        {
            Title = "Concert",
            StartDateUtc = showEnd.AddHours(-3),
            EndDateUtc = showEnd.AddDays(1)
        };
        var show = new EventShow
        {
            Event = ev,
            ShowTitle = "Day 1",
            StartTimeUtc = showEnd.AddHours(-3),
            EndTimeUtc = showEnd
        };
        var tier = new TicketTier
        {
            Name = "VIP",
            Event = ev,
            EventShow = show,
            AvailableQuantity = 50
        };

        ExpirationPolicy.CanExpireTier(tier, ev, show, showEnd.AddSeconds(-1)).Should().BeFalse();
        var act = () => tier.ExpireTier(ev, show, showEnd.AddSeconds(-1));
        act.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void ExpireTier_AtShowDateTime_MarksExpiredAndBlocksModifications()
    {
        var showEnd = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var show = new EventShow
        {
            ShowTitle = "Day 1",
            StartTimeUtc = showEnd.AddHours(-3),
            EndTimeUtc = showEnd
        };
        var tier = new TicketTier
        {
            Name = "VIP",
            EventShow = show,
            AvailableQuantity = 50
        };

        tier.ExpireTier(null, show, showEnd);
        tier.Status.Should().Be(TicketTierStatus.Expired);

        var reopenAct = () => tier.ReopenTier();
        reopenAct.Should().Throw<InvalidStateTransitionException>();

        var setAct = () => tier.SetStatus(TicketTierStatus.Available);
        setAct.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void ExpireEvent_BeforeAndAtEventEnd_EnforcesValidationAndImmutability()
    {
        var eventEnd = new DateTimeOffset(2026, 12, 25, 22, 0, 0, TimeSpan.Zero);
        var ev = new Event
        {
            Title = "Festival",
            StartDateUtc = eventEnd.AddDays(-2),
            EndDateUtc = eventEnd,
            Status = EventStatus.Live
        };

        var actBefore = () => ev.ExpireEvent(eventEnd.AddMinutes(-5));
        actBefore.Should().Throw<InvalidStateTransitionException>();

        ev.ExpireEvent(eventEnd);
        ev.Status.Should().Be(EventStatus.Expired);

        var reopenAct = () => ev.ReopenEvent(eventEnd.AddMinutes(10));
        reopenAct.Should().Throw<InvalidStateTransitionException>();

        var closeAct = () => ev.CloseEvent();
        closeAct.Should().Throw<InvalidStateTransitionException>();
    }

    [Fact]
    public void AvailabilityPolicy_ExpiredEntity_IsNeverBookable()
    {
        var now = new DateTimeOffset(2026, 12, 20, 21, 0, 0, TimeSpan.Zero);
        var ev = new Event
        {
            Title = "Live Show",
            IsPublished = true,
            Status = EventStatus.Expired,
            StartDateUtc = now.AddHours(-4),
            EndDateUtc = now.AddHours(-1)
        };
        var tier = new TicketTier
        {
            Name = "General",
            AvailableQuantity = 100,
            SoldCount = 0,
            Status = TicketTierStatus.Available
        };

        var result = AvailabilityPolicy.Evaluate(ev, null, tier, now);
        result.IsBookable.Should().BeFalse();
        result.Status.Should().Be(AvailabilityStatus.SaleEnded);
    }
}
