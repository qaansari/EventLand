namespace EventLand.UnitTests;

using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EventLand.Api.Controllers.Admin;
using EventLand.Application.Common;
using EventLand.Application.Common.Models;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;
using EventLand.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

public class PayProHardeningAndVisibilityTests : IDisposable
{
    private readonly SqliteConnection _connection;

    public PayProHardeningAndVisibilityTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    public void Dispose()
    {
        _connection.Close();
        _connection.Dispose();
    }

    private TestDbContext CreateContext()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = OFF;";
        cmd.ExecuteNonQuery();

        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlite(_connection)
            .Options;

        var context = new TestDbContext(options);
        context.Database.EnsureCreated();

        if (!context.Events.Any(e => e.Id == 1))
        {
            context.Events.Add(new Event { Id = 1, Title = "Seed Event", OrganizerId = 1 });
        }
        if (!context.TicketTiers.Any(t => t.Id == 1))
        {
            context.TicketTiers.Add(new TicketTier { Id = 1, EventId = 1, Name = "General", Price = 1000m, AvailableQuantity = 100 });
        }
        context.SaveChanges();

        return context;
    }

    private sealed class StaticOptionsMonitor : IOptionsMonitor<PayProOptions>
    {
        public StaticOptionsMonitor(PayProOptions currentValue) => CurrentValue = currentValue;
        public PayProOptions CurrentValue { get; }
        public PayProOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<PayProOptions, string?> listener) => null;
    }

    private sealed class StubPayProClient : IPayProClient
    {
        private readonly PayProOrderStatusResult _statusResult;
        public StubPayProClient(PayProOrderStatusResult statusResult) => _statusResult = statusResult;

        public Task<string?> GetAuthTokenAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>("stub-token");

        public Task<PayProCreateOrderResult> CreateOrderAsync(
            string orderNumber, decimal amount, string customerName, string customerEmail,
            string customerPhone, DateTimeOffset? dueDate, string? returnUrl = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new PayProCreateOrderResult(true, "00", "PP-1", "https://paypro.test", null, orderNumber, null, amount, null));

        public Task<PayProOrderStatusResult> QueryOrderStatusAsync(
            string orderNumber, string? payProId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(_statusResult);
    }

    private static IOptionsMonitor<PayProOptions> CreateOptionsMonitor(bool isDemo = false) =>
        new StaticOptionsMonitor(new PayProOptions
        {
            Environment = isDemo ? "Demo" : "Production",
            BaseUrl = "https://api.paypro.com.pk",
            ClientId = "test-client",
            ClientSecret = "test-secret",
            Username = "test-user",
            Password = "test-password"
        });

    [Fact]
    public async Task ProcessIpnCallbackAsync_RejectsForgedPaidIpn_WhenPayProRemoteStatusIsUnpaid()
    {
        using var context = CreateContext();
        var booking = new Booking
        {
            Id = 101,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-FORGE-01",
            CustomerName = "Attacker",
            CustomerEmail = "attacker@example.com",
            CustomerPhone = "03001234567",
            Quantity = 1,
            UnitPrice = 2500m,
            TotalAmount = 2500m,
            PaymentMethod = PaymentMethod.PayPro
        };
        booking.BeginPayProPayment(DateTimeOffset.UtcNow, "PayProClient");
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var service = new PayProService(
            new StubPayProClient(new PayProOrderStatusResult(true, "UNPAID", 2500m, 0m, "EVL-FORGE-01", "PP-101", null, null)),
            CreateOptionsMonitor(isDemo: false),
            context,
            context,
            new FakeNotificationService(),
            NullLogger<PayProService>.Instance);

        var result = await service.ProcessIpnCallbackAsync(
            new PayProIpnRequestDto(
                InvoiceId: "PP-101",
                BookingRef: "EVL-FORGE-01",
                AmountPaid: 2500m,
                AmountPayable: 2500m,
                Status: "PAID",
                TransactionId: "TXN-101",
                PaymentDate: DateTimeOffset.UtcNow,
                Signature: null));

        result.Success.Should().BeFalse();
        result.Status.Should().Be("PAYMENT_NOT_CONFIRMED");

        var saved = await context.Bookings.FirstAsync(b => b.BookingRef == "EVL-FORGE-01");
        saved.PaymentStatus.Should().Be(PaymentStatus.Pending);
        saved.State.Should().Be(BookingState.PaymentProcessing);
    }

    [Fact]
    public async Task ProcessIpnCallbackAsync_RejectsLatePayment_WhenBookingAlreadyExpired()
    {
        using var context = CreateContext();
        var booking = new Booking
        {
            Id = 102,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-EXPIRED-02",
            CustomerName = "Late Payer",
            CustomerEmail = "late@example.com",
            CustomerPhone = "03001234567",
            Quantity = 1,
            UnitPrice = 1500m,
            TotalAmount = 1500m,
            PaymentMethod = PaymentMethod.PayPro
        };
        booking.ExpireHold(DateTimeOffset.UtcNow.AddMinutes(-5));
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var service = new PayProService(
            new StubPayProClient(new PayProOrderStatusResult(true, "PAID", 1500m, 1500m, "EVL-EXPIRED-02", "PP-102", DateTimeOffset.UtcNow, "1Link")),
            CreateOptionsMonitor(isDemo: false),
            context,
            context,
            new FakeNotificationService(),
            NullLogger<PayProService>.Instance);

        var result = await service.ProcessIpnCallbackAsync(
            new PayProIpnRequestDto(
                InvoiceId: "PP-102",
                BookingRef: "EVL-EXPIRED-02",
                AmountPaid: 1500m,
                AmountPayable: 1500m,
                Status: "PAID",
                TransactionId: "TXN-102",
                PaymentDate: DateTimeOffset.UtcNow,
                Signature: null));

        result.Success.Should().BeFalse();
        result.Status.Should().Be("LATE_PAYMENT_REQUIRES_REVIEW");

        var saved = await context.Bookings.FirstAsync(b => b.BookingRef == "EVL-EXPIRED-02");
        saved.State.Should().Be(BookingState.Expired);
        saved.PaymentStatus.Should().NotBe(PaymentStatus.Paid);
    }

    [Fact]
    public void UpdateBookingStatus_HasRequireAdminPolicyAttribute()
    {
        var method = typeof(AdminBookingsController).GetMethod(nameof(AdminBookingsController.UpdateBookingStatus));
        method.Should().NotBeNull();
        var attrs = method!.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true);
        attrs.Should().ContainSingle(a => ((AuthorizeAttribute)a).Policy == AppPolicies.RequireAdmin);
    }

    [Fact]
    public async Task OrganizerCaller_IsForcedToPaidOnly_InGetBookingsAndExportBookings()
    {
        using var context = CreateContext();
        var organizer = new Organizer { Id = 42, Name = "Test Org", Email = "org@test.com" };
        var ev = new Event { Id = 10, Title = "Concert", OrganizerId = 42, Organizer = organizer };
        var tier = new TicketTier { Id = 5, EventId = 10, Name = "VIP", Price = 2000m, AvailableQuantity = 50 };

        var paidBooking = new Booking
        {
            Id = 1,
            EventId = 10,
            Event = ev,
            TicketTierId = 5,
            TicketTier = tier,
            BookingRef = "EVL-PAID-1",
            CustomerName = "=CMD|'/C calc'!A0",
            CustomerEmail = "paid@example.com",
            CustomerPhone = "03001234567",
            Quantity = 1,
            UnitPrice = 2000m,
            SubtotalAmount = 2000m,
            PlatformFee = 100m,
            TotalAmount = 2100m,
            PaymentMethod = PaymentMethod.PayPro
        };
        paidBooking.BeginPayProPayment(DateTimeOffset.UtcNow, "test");
        paidBooking.PayProSuccess(DateTimeOffset.UtcNow, "test");

        var pendingBooking = new Booking
        {
            Id = 2,
            EventId = 10,
            Event = ev,
            TicketTierId = 5,
            TicketTier = tier,
            BookingRef = "EVL-UNPAID-2",
            CustomerName = "Unpaid User",
            CustomerEmail = "unpaid@example.com",
            CustomerPhone = "03009999999",
            Quantity = 1,
            UnitPrice = 2000m,
            TotalAmount = 2100m,
            PaymentMethod = PaymentMethod.PayPro
        };

        context.Organizers.Add(organizer);
        context.Events.Add(ev);
        context.TicketTiers.Add(tier);
        context.Bookings.AddRange(paidBooking, pendingBooking);
        await context.SaveChangesAsync();

        var adminService = new AdminService(context, new FakeCacheService(), NullLogger<AdminService>.Instance);
        var controller = new AdminBookingsController(adminService);
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Organizer"),
            new Claim("organizerId", "42")
        }, "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };

        // Even if Organizer attempts paidOnly: false & paymentStatus: "Pending", server returns Paid + Confirmed only
        var listResult = await controller.GetBookings(null, null, 1, 10, paymentStatus: "Pending", paidOnly: false);
        var ok = listResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        var paged = ok.Value.Should().BeOfType<PagedResult<BookingDto>>().Subject;
        paged.Items.Should().ContainSingle(b => b.BookingRef == "EVL-PAID-1");

        var exportResult = await controller.ExportBookings(null, null, paymentStatus: "Pending", paidOnly: false, CancellationToken.None);
        var fileResult = exportResult.Should().BeOfType<FileContentResult>().Subject;
        var csvText = Encoding.UTF8.GetString(fileResult.FileContents);
        csvText.Should().Contain("\"'=CMD|'/C calc'!A0\"");
        csvText.Should().Contain("EVL-PAID-1");
        csvText.Should().NotContain("EVL-UNPAID-2");
    }

    [Fact]
    public async Task AdminEventsController_ScopesGetEventsToOrganizer_AndLocksMutationsToAdmin()
    {
        using var context = CreateContext();
        var country = new Country { Id = 1, Name = "Pakistan", Code = "PK" };
        var city = new City { Id = 1, Name = "Karachi", CountryId = 1, Country = country };
        var venue = new Venue { Id = 1, Name = "Arts Council", CityId = 1, City = city };
        var org42 = new Organizer { Id = 42, Name = "Org 42", Email = "org42@test.com" };
        var org99 = new Organizer { Id = 99, Name = "Org 99", Email = "org99@test.com" };
        var ev42 = new Event { Id = 420, Title = "Org 42 Concert", OrganizerId = 42, Organizer = org42, CountryId = 1, Country = country, CityId = 1, City = city, VenueId = 1, Venue = venue };
        var ev99 = new Event { Id = 990, Title = "Org 99 Concert", OrganizerId = 99, Organizer = org99, CountryId = 1, Country = country, CityId = 1, City = city, VenueId = 1, Venue = venue };

        context.Countries.Add(country);
        context.Cities.Add(city);
        context.Venues.Add(venue);
        context.Organizers.AddRange(org42, org99);
        context.Events.AddRange(ev42, ev99);
        await context.SaveChangesAsync();

        var adminService = new AdminService(context, new FakeCacheService(), NullLogger<AdminService>.Instance);
        var controller = new AdminEventsController(adminService);
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Organizer"),
            new Claim("organizerId", "42")
        }, "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };

        var result = await controller.GetEvents(1, 50);
        var ok = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var paged = ok.Value.Should().BeOfType<PagedResult<EventSummaryDto>>().Subject;
        paged.Items.Should().ContainSingle(e => e.Id == 420 && e.OrganizerId == 42);

        foreach (var methodName in new[]
        {
            nameof(AdminEventsController.CreateEvent),
            nameof(AdminEventsController.UpdateEvent),
            nameof(AdminEventsController.DeleteEvent),
            nameof(AdminEventsController.ToggleClose)
        })
        {
            var method = typeof(AdminEventsController).GetMethod(methodName);
            method.Should().NotBeNull();
            var attrs = method!.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true);
            attrs.Should().ContainSingle(a => ((AuthorizeAttribute)a).Policy == AppPolicies.RequireAdmin);
        }
    }

    [Fact]
    public async Task PaymentFeeService_DoesNotDoubleChargeProcessingFee_ForUnifiedPayPro()
    {
        using var context = CreateContext();
        context.PaymentConfigs.Add(new PaymentConfig
        {
            Id = 50,
            Provider = "PayPro",
            PaymentMethod = "paypro",
            DisplayName = "PayPro Online Checkout",
            PercentageFee = 2.80m,
            FixedFee = 0m,
            IsActive = true
        });
        await context.SaveChangesAsync();

        var feeService = new EventLand.Application.Services.PaymentFeeService(context);
        var quote = await feeService.CalculateTotalAsync(1000m, "paypro");

        quote.Subtotal.Should().Be(1000m);
        quote.PlatformFee.Should().Be(49m);
        quote.ProcessingFee.Should().Be(0m);
        quote.TotalAmount.Should().Be(1049m);
    }

    private sealed class FakeCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? absoluteExpiration = null) => Task.CompletedTask;
        public Task<bool> TrySetOnceAsync(string key, TimeSpan expiration) => Task.FromResult(true);
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefixKey) => Task.CompletedTask;
        public Task ClearEventCacheAsync(int? eventId = null) => Task.CompletedTask;
        public Task<SeatHoldResult> TryHoldSeatsGranularAsync(int eventId, List<int> seatIds, string ownerToken, TimeSpan holdDuration, int? eventShowId = null)
            => Task.FromResult(new SeatHoldResult(true, new List<int>(), null));
        public Task<bool> HoldSeatsAsync(int eventId, List<int> seatIds, string email, TimeSpan holdDuration, int? eventShowId = null) => Task.FromResult(true);
        public Task ReleaseSeatsAsync(int eventId, List<int> seatIds, int? eventShowId = null, string? expectedOwnerEmail = null) => Task.CompletedTask;
        public Task<List<int>> GetHeldSeatIdsAsync(int eventId, int? eventShowId = null) => Task.FromResult(new List<int>());
    }
}
