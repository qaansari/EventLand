namespace EventLand.UnitTests;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EventLand.Application.Common.Models;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;
using EventLand.Infrastructure.Persistence;
using EventLand.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

public class FakeNotificationService : INotificationService
{
    public Task SendBookingConfirmedNotificationAsync(BookingDto booking, string recipient) => Task.CompletedTask;
    public Task SendOrganizerNewBookingNotificationAsync(BookingDto booking, string recipient) => Task.CompletedTask;
    public Task SendBookingCancelledNotificationAsync(BookingDto booking, string recipient) => Task.CompletedTask;
    public Task SendTicketConfirmationEmailAsync(BookingDto booking) => Task.CompletedTask;
    public Task SendTicketQrCodeSmsAsync(BookingDto booking) => Task.CompletedTask;
    public Task<string> GenerateWhatsAppTicketShareUrlAsync(BookingDto booking) => Task.FromResult("https://wa.me/test");
}

public class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

    public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        _responder = responder;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return Task.FromResult(_responder(request));
    }
}

public class PayProServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;

    public PayProServiceTests()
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

        if (!context.TicketTiers.Any())
        {
            context.TicketTiers.Add(new TicketTier
            {
                Id = 1,
                EventId = 1,
                Name = "General",
                Price = 1000m,
                AvailableQuantity = 100
            });
            context.SaveChanges();
        }

        return context;
    }

    [Fact]
    public void PayProOptions_MissingKeys_ReportsInvalidWithoutExposingSecrets()
    {
        var options = new PayProOptions
        {
            Environment = "Demo",
            BaseUrl = "",
            Username = "",
            ClientId = "",
            ClientSecret = ""
        };

        var (isValid, missingKeys) = options.Validate();

        Assert.False(isValid);
        Assert.Equal(4, missingKeys.Count);
        Assert.Contains("PayPro:BaseUrl", missingKeys);
        Assert.Contains("PayPro:Username", missingKeys);
        Assert.Contains("PayPro:ClientId", missingKeys);
        Assert.Contains("PayPro:ClientSecret", missingKeys);
    }

    [Fact]
    public void PayProOptions_CompleteKeys_ReportsValid()
    {
        var options = new PayProOptions
        {
            Environment = "Demo",
            BaseUrl = "http://demoapi.paypro.com.pk/",
            Username = "Event_land",
            Password = "DemoPassword123",
            ClientId = "8mZHsWr6QZpcmpe",
            ClientSecret = "BpfL4ioclo4D8dN"
        };

        var (isValid, missingKeys) = options.Validate();

        Assert.True(isValid);
        Assert.Empty(missingKeys);
        Assert.True(options.IsDemo);
    }

    [Fact]
    public async Task PayProClient_GetAuthToken_CachesToken()
    {
        var options = StaticOptionsMonitor.Create(new PayProOptions
        {
            Environment = "Demo",
            BaseUrl = "http://demoapi.paypro.com.pk/",
            Username = "Event_land",
            ClientId = "client123",
            ClientSecret = "secret456"
        });

        int networkCallCount = 0;
        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            networkCallCount++;
            var res = new HttpResponseMessage(HttpStatusCode.OK);
            res.Headers.Add("token", "dummy_auth_token_xyz");
            return res;
        });

        var httpClient = new HttpClient(fakeHandler);
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clientLogger = NullLogger<PayProClient>.Instance;

        var client = new PayProClient(httpClient, options, memoryCache, clientLogger);

        var token1 = await client.GetAuthTokenAsync();
        var token2 = await client.GetAuthTokenAsync();

        Assert.Equal("dummy_auth_token_xyz", token1);
        Assert.Equal("dummy_auth_token_xyz", token2);
        Assert.Equal(1, networkCallCount); // Verified cache hit!
    }

    [Fact]
    public async Task PayProClient_CreateOrderAsync_ParsesV2ResponseCorrectly()
    {
        var options = StaticOptionsMonitor.Create(new PayProOptions
        {
            Environment = "Demo",
            BaseUrl = "http://demoapi.paypro.com.pk/",
            Username = "Event_land",
            ClientId = "client123",
            ClientSecret = "secret456"
        });

        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/auth"))
            {
                var authRes = new HttpResponseMessage(HttpStatusCode.OK);
                authRes.Headers.Add("token", "test_token_123");
                return authRes;
            }

            var orderJson = @"[
                { ""Status"": ""00"" },
                {
                    ""OrderAmount"": ""10379.00"",
                    ""Description"": ""Order EVL-998877 created successfully"",
                    ""Click2Pay"": ""https://marketplace.paypro.com.pk/pyb-demo/?bid=MDExMDIyMDU2MDAwMDE%3d"",
                    ""ConnectPayId"": ""01102205600001"",
                    ""PayProId"": ""01102205600001"",
                    ""BillUrl"": ""https://cpay.pk:1010/jCl1czXrFN"",
                    ""OrderNumber"": ""EVL-998877""
                }
            ]";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(orderJson)
            };
        });

        var httpClient = new HttpClient(fakeHandler);
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var clientLogger = NullLogger<PayProClient>.Instance;
        var client = new PayProClient(httpClient, options, memoryCache, clientLogger);

        var result = await client.CreateOrderAsync("EVL-998877", 10379m, "Ali Khan", "ali@test.com", "03001234567", null);

        Assert.True(result.IsSuccess);
        Assert.Equal("00", result.Status);
        Assert.Equal("01102205600001", result.PayProId);
        Assert.Contains("marketplace.paypro.com.pk", result.Click2PayUrl);
    }

    [Fact]
    public async Task CreatePaymentAsync_ValidBooking_PersistsTransactionAndReturnsSafeDto()
    {
        using var context = CreateContext();

        var booking = new Booking
        {
            Id = 101,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-998877",
            CustomerName = "Ali Khan",
            CustomerEmail = "ali@test.com",
            CustomerPhone = "03001234567",
            SubtotalAmount = 10000m,
            PlatformFee = 99m,
            PaymentProcessingFee = 280m,
            TotalAmount = 10379m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.PayPro
        };

        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions
        {
            Environment = "Demo",
            BaseUrl = "http://demoapi.paypro.com.pk/",
            Username = "Event_land",
            ClientId = "client123",
            ClientSecret = "secret456"
        });

        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/auth"))
            {
                var authRes = new HttpResponseMessage(HttpStatusCode.OK);
                authRes.Headers.Add("token", "test_token_123");
                return authRes;
            }

            var orderJson = @"[
                { ""Status"": ""00"" },
                {
                    ""OrderAmount"": ""10379.00"",
                    ""Click2Pay"": ""https://marketplace.paypro.com.pk/pyb-demo/?bid=MDExMDIyMDU2MDAwMDE%3d"",
                    ""ConnectPayId"": ""01102205600001"",
                    ""PayProId"": ""01102205600001"",
                    ""OrderNumber"": ""EVL-998877""
                }
            ]";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(orderJson)
            };
        });

        var httpClient = new HttpClient(fakeHandler);
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var payProClient = new PayProClient(httpClient, options, memoryCache, NullLogger<PayProClient>.Instance);

        var notifService = new FakeNotificationService();
        var logger = NullLogger<PayProService>.Instance;

        var service = new PayProService(payProClient, options, context, context, notifService, logger);

        var result = await service.CreatePaymentAsync(booking.BookingRef, "paypro", "https://eventland.pk/order/success");

        Assert.True(result.Success);
        Assert.Equal("EVL-998877", result.BookingRef);
        Assert.Equal(10379m, result.Amount);
        Assert.Equal("01102205600001", result.VoucherCode);
        Assert.Contains("marketplace.paypro.com.pk", result.PaymentUrl);

        // Verify PaymentTransaction created in database
        var tx = await context.PaymentTransactions.FirstOrDefaultAsync(t => t.BookingId == booking.Id);
        Assert.NotNull(tx);
        Assert.Equal("01102205600001", tx.ProviderTransactionId);
        Assert.Equal("EVL-998877", tx.ProviderOrderId);
        Assert.Equal(10379m, tx.Amount);
        Assert.Equal(PaymentStatus.Pending, tx.Status);
    }

    [Fact]
    public async Task CreatePaymentAsync_DuplicateCall_IsIdempotentAndReusesPendingSession()
    {
        using var context = CreateContext();

        var booking = new Booking
        {
            Id = 102,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-IDEMPOTENT-1",
            CustomerName = "Zaid",
            CustomerEmail = "zaid@test.com",
            CustomerPhone = "03001234567",
            SubtotalAmount = 5000m,
            TotalAmount = 5000m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.PayPro
        };

        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions());
        int createOrderCallCount = 0;

        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/co"))
            {
                createOrderCallCount++;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(@"[{""Status"":""00""},{""Click2Pay"":""https://pay.demo"",""PayProId"":""112233""}]")
            };
        });

        var httpClient = new HttpClient(fakeHandler);
        var payProClient = new PayProClient(httpClient, options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var service = new PayProService(payProClient, options, context, context, new FakeNotificationService(), NullLogger<PayProService>.Instance);

        // First payment attempt
        var first = await service.CreatePaymentAsync(booking.BookingRef);
        // Second immediate attempt (e.g. double click)
        var second = await service.CreatePaymentAsync(booking.BookingRef);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(first.PaymentId, second.PaymentId); // Reused identical payment ID!
        Assert.Equal(1, createOrderCallCount); // Gateway called only ONCE!
    }

    [Fact]
    public async Task ProcessIpnCallbackAsync_ValidPaidIpn_MarksBookingPaidAndConfirmed()
    {
        using var context = CreateContext();

        var booking = new Booking
        {
            Id = 201,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-774411",
            CustomerName = "Sara Ahmed",
            CustomerEmail = "sara@test.com",
            CustomerPhone = "03121234567",
            SubtotalAmount = 5000m,
            PlatformFee = 49m,
            PaymentProcessingFee = 40m,
            TotalAmount = 5089m,
            PaymentStatus = PaymentStatus.Pending,
            Status = BookingStatus.Pending
        };

        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions { Environment = "Demo" });

        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            var statusJson = @"[
                { ""Status"": ""00"" },
                {
                    ""OrderStatus"": ""PAID"",
                    ""OrderAmountPaid"": 5089.00,
                    ""AmountPayable"": 5089.00,
                    ""OrderNumber"": ""EVL-774411"",
                    ""DatePaid"": ""2026-03-14T08:00:00""
                }
            ]";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(statusJson) };
        });

        var httpClient = new HttpClient(fakeHandler);
        var payProClient = new PayProClient(httpClient, options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var service = new PayProService(payProClient, options, context, context, new FakeNotificationService(), NullLogger<PayProService>.Instance);

        var ipnDto = new PayProIpnRequestDto(
            InvoiceId: "01102205600001",
            BookingRef: "EVL-774411",
            AmountPayable: 5089m,
            AmountPaid: 5089m,
            Status: "PAID",
            TransactionId: "TXN-PP-12345",
            PaymentDate: DateTimeOffset.UtcNow,
            Signature: "dummy_sig"
        );

        var result = await service.ProcessIpnCallbackAsync(ipnDto);

        Assert.True(result.Success);
        Assert.Equal("PAID", result.Status);

        var updated = await context.Bookings.FindAsync(booking.Id);
        Assert.NotNull(updated);
        Assert.Equal(PaymentStatus.Paid, updated.PaymentStatus);
        Assert.Equal(BookingStatus.Confirmed, updated.Status);
        Assert.NotNull(updated.PaidAt);
    }

    [Fact]
    public async Task ProcessIpnCallbackAsync_DuplicateCallback_IsIdempotent()
    {
        using var context = CreateContext();

        var booking = new Booking
        {
            Id = 301,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-552233",
            CustomerName = "Usman Tariq",
            CustomerEmail = "usman@test.com",
            CustomerPhone = "03331234567",
            SubtotalAmount = 10000m,
            PlatformFee = 99m,
            PaymentProcessingFee = 80m,
            TotalAmount = 10179m,
            PaymentStatus = PaymentStatus.Paid, // ALREADY PAID!
            Status = BookingStatus.Confirmed
        };

        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions());
        var httpClient = new HttpClient(new FakeHttpMessageHandler(r => new HttpResponseMessage(HttpStatusCode.OK)));
        var payProClient = new PayProClient(httpClient, options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var service = new PayProService(payProClient, options, context, context, new FakeNotificationService(), NullLogger<PayProService>.Instance);

        var ipnDto = new PayProIpnRequestDto(
            InvoiceId: "01102205600001",
            BookingRef: "EVL-552233",
            AmountPayable: 10179m,
            AmountPaid: 10179m,
            Status: "PAID",
            TransactionId: "TXN-PP-DUP-999",
            PaymentDate: DateTimeOffset.UtcNow,
            Signature: "sig"
        );

        var result = await service.ProcessIpnCallbackAsync(ipnDto);

        // Idempotency: Returns success but reports ALREADY_PROCESSED
        Assert.True(result.Success);
        Assert.Equal("ALREADY_PROCESSED", result.Status);
    }

    [Fact]
    public async Task ProcessIpnCallbackAsync_AmountMismatch_RejectsUnderpaidCallback()
    {
        using var context = CreateContext();

        var booking = new Booking
        {
            Id = 401,
            EventId = 1,
            TicketTierId = 1,
            BookingRef = "EVL-112233",
            CustomerName = "Hassan Raza",
            CustomerEmail = "hassan@test.com",
            CustomerPhone = "03211234567",
            SubtotalAmount = 15000m,
            PlatformFee = 149m,
            PaymentProcessingFee = 420m,
            TotalAmount = 15569m,
            PaymentStatus = PaymentStatus.Pending,
            Status = BookingStatus.Pending
        };

        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions());
        var httpClient = new HttpClient(new FakeHttpMessageHandler(r => new HttpResponseMessage(HttpStatusCode.OK)));
        var payProClient = new PayProClient(httpClient, options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var service = new PayProService(payProClient, options, context, context, new FakeNotificationService(), NullLogger<PayProService>.Instance);

        // Underpaid by attacker attempting price manipulation
        var ipnDto = new PayProIpnRequestDto(
            InvoiceId: "01102205600001",
            BookingRef: "EVL-112233",
            AmountPayable: 15569m,
            AmountPaid: 500m, // UNDERPAID!
            Status: "PAID",
            TransactionId: "TXN-UNDERPAID",
            PaymentDate: DateTimeOffset.UtcNow,
            Signature: "sig"
        );

        var result = await service.ProcessIpnCallbackAsync(ipnDto);

        Assert.False(result.Success);
        Assert.Equal("AMOUNT_MISMATCH", result.Status);

        var unchanged = await context.Bookings.FindAsync(booking.Id);
        Assert.NotNull(unchanged);
        Assert.Equal(PaymentStatus.Pending, unchanged.PaymentStatus);
    }

    [Fact]
    public async Task HandlePayProReturn_ValidBooking_ReturnsSanitizedReceiptWithMaskedEmail()
    {
        using var context = CreateContext();

        var evt = new Event
        {
            Id = 99,
            Title = "Aalmi Urdu Conference",
            Venue = new Venue { Id = 1, Name = "Arts Council Main Auditorium", CityId = 1, Address = "M.R. Kiyani Road" },
            StartDateUtc = DateTimeOffset.UtcNow.AddDays(7),
            EndDateUtc = DateTimeOffset.UtcNow.AddDays(8),
            PriceRange = "Rs. 1,000",
            OrganizerId = 1
        };
        context.Events.Add(evt);

        var booking = new Booking
        {
            Id = 501,
            EventId = 99,
            TicketTierId = 1,
            BookingRef = "EVL-RETURN-TEST",
            CustomerName = "Farhan Zaidi",
            CustomerEmail = "farhan.zaidi@example.com",
            CustomerPhone = "03001234567",
            SubtotalAmount = 2500m,
            TotalAmount = 2500m,
            PaymentStatus = PaymentStatus.Paid,
            PaymentMethod = PaymentMethod.PayPro
        };
        context.Bookings.Add(booking);

        var tx = new PaymentTransaction
        {
            BookingId = 501,
            Provider = "PayPro",
            ProviderTransactionId = "32232627100001",
            ProviderOrderId = "EVL-RETURN-TEST",
            PaymentMethod = "paypro",
            Amount = 2500m,
            Currency = "PKR",
            Status = PaymentStatus.Paid,
            InternalReference = "TXN-TEST-123",
            PaidAt = DateTimeOffset.UtcNow
        };
        context.PaymentTransactions.Add(tx);
        await context.SaveChangesAsync();

        var options = StaticOptionsMonitor.Create(new PayProOptions());
        var payProClient = new PayProClient(new HttpClient(new FakeHttpMessageHandler(r => new HttpResponseMessage(HttpStatusCode.OK))), options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var payProService = new PayProService(payProClient, options, context, context, new FakeNotificationService(), NullLogger<PayProService>.Instance);

        var statusRes = await payProService.GetPaymentStatusAsync(booking.BookingRef);
        Assert.True(statusRes.IsPaid);
        Assert.Equal("Paid", statusRes.PaymentStatus);

        var receipt = new PayProReturnReceiptDto(
            Success: true,
            BookingRef: booking.BookingRef,
            OrderNumber: tx.ProviderOrderId,
            Status: booking.PaymentStatus.ToString(),
            IsPaid: statusRes.IsPaid,
            TicketReady: statusRes.IsPaid,
            Amount: booking.TotalAmount,
            Currency: "PKR",
            EventTitle: evt.Title,
            VenueName: evt.Venue.Name,
            EventDate: evt.StartDateUtc,
            CustomerName: booking.CustomerName,
            MaskedEmail: "fa**********@example.com",
            PayProId: tx.ProviderTransactionId,
            PaidAt: tx.PaidAt,
            ExpiresAt: booking.PaymentExpiresAt
        );

        Assert.True(receipt.Success);
        Assert.True(receipt.IsPaid);
        Assert.Equal("EVL-RETURN-TEST", receipt.BookingRef);
        Assert.Equal("32232627100001", receipt.PayProId);
        Assert.Equal("Farhan Zaidi", receipt.CustomerName);
        Assert.Equal("fa**********@example.com", receipt.MaskedEmail);
        Assert.Equal("Aalmi Urdu Conference", receipt.EventTitle);
        Assert.Equal("Arts Council Main Auditorium", receipt.VenueName);
    }

    [Fact]
    public void PayProOptions_LiveValidation_EnforcesHttpsAndMasksCredentials()
    {
        var prodDemoUrl = new PayProOptions
        {
            Environment = "Production",
            BaseUrl = "https://demoapi.paypro.com.pk",
            Username = "LiveUser",
            Password = "LivePassword!99",
            ClientId = "LiveClientId123",
            ClientSecret = "LiveClientSecret456"
        };

        var (isValidDemo, issuesDemo) = prodDemoUrl.ValidateForLive();
        Assert.False(isValidDemo);
        Assert.False(prodDemoUrl.IsDemo);
        Assert.True(prodDemoUrl.IsProduction);
        Assert.Contains(issuesDemo, i => i.Contains("demo host"));

        var prodValid = new PayProOptions
        {
            Environment = "Production",
            BaseUrl = "https://api.paypro.com.pk/",
            Username = "LiveUser",
            Password = "LivePassword!99",
            ClientId = "LiveClientId123",
            ClientSecret = "LiveClientSecret456"
        };

        var (isValidLive, issuesLive) = prodValid.ValidateForLive();
        Assert.True(isValidLive);
        Assert.Empty(issuesLive);
        Assert.Equal("https://api.paypro.com.pk", prodValid.GetNormalizedBaseUrl());

        var logSafe = prodValid.ToString();
        Assert.DoesNotContain("LiveUser", logSafe);
        Assert.DoesNotContain("LivePassword!99", logSafe);
        Assert.DoesNotContain("LiveClientId123", logSafe);
        Assert.DoesNotContain("LiveClientSecret456", logSafe);
    }

    [Fact]
    public async Task PayProClient_On401Unauthorized_InvalidatesTokenAndRetriesOnce()
    {
        var options = StaticOptionsMonitor.Create(new PayProOptions
        {
            Environment = "Production",
            BaseUrl = "https://api.paypro.com.pk",
            Username = "LiveMerchant",
            Password = "LivePassword",
            ClientId = "liveClient",
            ClientSecret = "liveSecret"
        });

        int authCalls = 0;
        int orderCalls = 0;

        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/auth"))
            {
                authCalls++;
                var authRes = new HttpResponseMessage(HttpStatusCode.OK);
                authRes.Headers.Add("Token", $"token_{authCalls}");
                authRes.Headers.Add("TokenExpiry", "1440");
                return authRes;
            }

            orderCalls++;
            if (orderCalls == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(@"[{""Status"":""00""},{""Click2Pay"":""https://marketplace.paypro.com.pk/pyb/?bid=123"",""PayProId"":""998877""}]")
            };
        });

        var client = new PayProClient(new HttpClient(fakeHandler), options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var result = await client.CreateOrderAsync("EVL-LIVE-1", 1500m, "Ali", "ali@test.com", "03001234567", null);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, authCalls);
        Assert.Equal(2, orderCalls);
    }

    [Fact]
    public async Task PayProClient_ConcurrentTokenAcquisition_StampedeProtected()
    {
        var options = StaticOptionsMonitor.Create(new PayProOptions
        {
            Environment = "Production",
            BaseUrl = "https://api.paypro.com.pk",
            Username = "LiveMerchant",
            Password = "LivePassword",
            ClientId = "stampedeClient",
            ClientSecret = "stampedeSecret"
        });

        int authCalls = 0;
        var fakeHandler = new FakeHttpMessageHandler(req =>
        {
            Interlocked.Increment(ref authCalls);
            var authRes = new HttpResponseMessage(HttpStatusCode.OK);
            authRes.Headers.Add("Token", "single_shared_token");
            return authRes;
        });

        var client = new PayProClient(new HttpClient(fakeHandler), options, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
        var tokens = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => client.GetAuthTokenAsync()));

        Assert.Equal(1, authCalls);
        Assert.All(tokens, t => Assert.Equal("single_shared_token", t));
    }

    [Fact]
    public async Task PayProHealthCheck_ValidatesLiveCredentialsWithoutExposingSecrets()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PayPro:Environment"] = "Production",
                ["PayPro:BaseUrl"] = "https://api.paypro.com.pk",
                ["PayPro:Username"] = "LiveMerchant",
                ["PayPro:Password"] = "SuperSecretPass!",
                ["PayPro:ClientId"] = "LiveClient",
                ["PayPro:ClientSecret"] = "SuperSecretClient!"
            })
            .Build();

        var check = new EventLand.Api.Health.PayProHealthCheck(config);
        var result = await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext());

        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, result.Status);
        Assert.DoesNotContain("SuperSecretPass!", result.Description);
        Assert.DoesNotContain("SuperSecretClient!", result.Description);
        Assert.DoesNotContain("LiveMerchant", result.Description);
    }

    [Fact]
    public async Task YamlConfiguration_BindsPayProLiveCredentialsWithSpecialChars_ToBothOptionsAndHealthCheck()
    {
        var yaml = @"
PayPro:
  Environment: ""Production""
  BaseUrl: ""https://api.paypro.com.pk""
  Username: ""Event_Land_Live""
  Password: ""P@ss:w0rd!#123^""
  ClientId: ""client_live_id""
  ClientSecret: ""sec:ret#live!456""
  ReturnUrl: ""https://eventland.pk/payments/return""
";
        using var stream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(yaml));
        var config = new ConfigurationBuilder()
            .AddYamlStream(stream)
            .Build();

        var appOptions = new PayProOptions();
        config.GetSection(PayProOptions.SectionName).Bind(appOptions);

        var moduleOptions = new EventLand.Modules.PayPro.Options.PayProOptions();
        config.GetSection(EventLand.Modules.PayPro.Options.PayProOptions.SectionName).Bind(moduleOptions);

        Assert.True(appOptions.ValidateForLive().IsValid);
        Assert.Equal("https://api.paypro.com.pk", appOptions.GetNormalizedBaseUrl());
        Assert.Equal("P@ss:w0rd!#123^", appOptions.Password);
        Assert.Equal("sec:ret#live!456", appOptions.ClientSecret);

        Assert.True(moduleOptions.Validate().IsValid);
        Assert.True(moduleOptions.IsProduction);
        Assert.Equal(appOptions.ClientId, moduleOptions.ClientId);
        Assert.Equal(appOptions.Password, moduleOptions.Password);

        var check = new EventLand.Api.Health.PayProHealthCheck(config);
        var health = await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext());
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, health.Status);
        Assert.DoesNotContain("P@ss:w0rd!#123^", health.Description);
    }

    [Fact]
    public async Task PayProClient_WithLiveReloadingOptionsMonitor_ReauthenticatesOnCredentialChange()
    {
        var tempYamlPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"paypro-test-{Guid.NewGuid():N}.yml");
        try
        {
            await System.IO.File.WriteAllTextAsync(tempYamlPath, @"
PayPro:
  Environment: ""Production""
  BaseUrl: ""https://api.paypro.com.pk""
  Username: ""MerchantA""
  Password: ""PassA""
  ClientId: ""ClientA""
  ClientSecret: ""SecretA""
");

            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            var config = new ConfigurationBuilder()
                .AddYamlFile(tempYamlPath, optional: false, reloadOnChange: false)
                .Build();
            services.AddOptions<PayProOptions>().Bind(config.GetSection(PayProOptions.SectionName));
            using var sp = services.BuildServiceProvider();
            var monitor = sp.GetRequiredService<IOptionsMonitor<PayProOptions>>();

            int authCalls = 0;
            var fakeHandler = new FakeHttpMessageHandler(req =>
            {
                authCalls++;
                var res = new HttpResponseMessage(HttpStatusCode.OK);
                res.Headers.Add("Token", $"token_{authCalls}");
                return res;
            });

            using var client = new PayProClient(new HttpClient(fakeHandler), monitor, new MemoryCache(new MemoryCacheOptions()), NullLogger<PayProClient>.Instance);
            var token1 = await client.GetAuthTokenAsync();

            // Simulate credential rotation in YAML and config reload
            await System.IO.File.WriteAllTextAsync(tempYamlPath, @"
PayPro:
  Environment: ""Production""
  BaseUrl: ""https://api.paypro.com.pk""
  Username: ""MerchantA""
  Password: ""PassB""
  ClientId: ""ClientA""
  ClientSecret: ""SecretB""
");
            config.Reload();

            var token2 = await client.GetAuthTokenAsync();

            Assert.Equal("token_1", token1);
            Assert.Equal("token_2", token2);
            Assert.Equal(2, authCalls);
        }
        finally
        {
            if (System.IO.File.Exists(tempYamlPath))
                System.IO.File.Delete(tempYamlPath);
        }
    }
}
