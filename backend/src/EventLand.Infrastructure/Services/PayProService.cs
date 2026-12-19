namespace EventLand.Infrastructure.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EventLand.Application.Common.Interfaces;
using EventLand.Application.Common.Models;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;
using EventLand.Domain.Exceptions;
using EventLand.Domain.StateMachines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using EventLand.Modules.PayPro.Entities;
using EventLand.Modules.PayPro.Persistence;

/// <summary>
/// Event Land PayPro Service orchestrating payment creation, status reconciliation,
/// idempotency protection, and ticket issuance with the PayPro V2 API.
/// </summary>
public class PayProService : IPayProService
{
    private readonly IPayProClient _payProClient;
    private readonly IOptionsMonitor<PayProOptions> _optionsMonitor;
    private readonly IApplicationDbContext _context;
    private readonly IPayProDbContext _payProDbContext;
    private readonly ICacheService? _cacheService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<PayProService> _logger;
    private readonly IHostEnvironment? _hostEnvironment;
    private readonly IServiceScopeFactory? _scopeFactory;

    public PayProService(
        IPayProClient payProClient,
        IOptionsMonitor<PayProOptions> optionsMonitor,
        IApplicationDbContext context,
        IPayProDbContext payProDbContext,
        INotificationService notificationService,
        ILogger<PayProService> logger,
        ICacheService? cacheService = null,
        IHostEnvironment? hostEnvironment = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _payProClient = payProClient;
        _optionsMonitor = optionsMonitor;
        _context = context;
        _payProDbContext = payProDbContext;
        _notificationService = notificationService;
        _logger = logger;
        _cacheService = cacheService;
        _hostEnvironment = hostEnvironment;
        _scopeFactory = scopeFactory;
    }

    private PayProOptions CurrentOptions => _optionsMonitor.CurrentValue;
    private bool AllowDemoBypass => CurrentOptions.IsDemo && (_hostEnvironment is null || !_hostEnvironment.IsProduction());

    /// <inheritdoc />
    public async Task<CreatePaymentResponseDto> CreatePaymentAsync(
        string bookingRef,
        string? paymentMethod = "paypro",
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bookingRef))
            throw new ArgumentException("Booking reference cannot be empty.", nameof(bookingRef));

        if (!CurrentOptions.IsDemo)
        {
            var (isValid, missingKeys) = CurrentOptions.Validate();
            if (!isValid)
            {
                _logger.LogError("Cannot initiate live PayPro payment: missing gateway configuration [{MissingKeys}].", string.Join(", ", missingKeys));
                throw new InvalidOperationException("PayPro payment gateway credentials are not fully configured.");
            }
        }

        var booking = await _context.Bookings
            .AsSplitQuery()
            .Include(b => b.PaymentTransactions)
            .FirstOrDefaultAsync(b => b.BookingRef == bookingRef && !b.IsDeleted, cancellationToken);

        if (booking is null)
            throw new KeyNotFoundException($"Booking '{bookingRef}' not found.");

        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            var existingPaidTx = booking.PaymentTransactions.FirstOrDefault(pt => pt.Status == PaymentStatus.Paid);
            return new CreatePaymentResponseDto(
                Success: true,
                BookingRef: booking.BookingRef,
                PaymentId: existingPaidTx?.Id ?? 0,
                Status: "Paid",
                Amount: booking.TotalAmount,
                Currency: "PKR",
                PaymentUrl: null,
                VoucherCode: existingPaidTx?.ProviderTransactionId,
                ExpiresAt: booking.PaymentExpiresAt,
                Message: "Booking is already paid."
            );
        }

        if (booking.Status == BookingStatus.Cancelled)
            throw new InvalidOperationException($"Booking '{bookingRef}' is cancelled and cannot accept payment.");

        if (booking.PaymentExpiresAt.HasValue && booking.PaymentExpiresAt.Value <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The reservation hold window for this booking has expired. Please create a new booking.");

        // IDEMPOTENCY CHECK: Reuse existing active pending payment attempt to prevent duplicate orders
        var now = DateTimeOffset.UtcNow;
        var existingActiveTx = booking.PaymentTransactions
            .Where(pt => pt.Status == PaymentStatus.Pending && (!pt.ExpiresAt.HasValue || pt.ExpiresAt.Value > now))
            .OrderByDescending(pt => pt.CreatedAt)
            .FirstOrDefault();

        if (existingActiveTx != null)
        {
            string? cachedUrl = null;
            string? cachedVoucher = existingActiveTx.ProviderTransactionId;

            if (!string.IsNullOrWhiteSpace(existingActiveTx.MetadataJson))
            {
                try
                {
                    using var metaDoc = JsonDocument.Parse(existingActiveTx.MetadataJson);
                    if (metaDoc.RootElement.TryGetProperty("click2Pay", out var c2p)) cachedUrl = c2p.GetString();
                    if (metaDoc.RootElement.TryGetProperty("voucherCode", out var vc) && !string.IsNullOrWhiteSpace(vc.GetString())) cachedVoucher = vc.GetString();
                }
                catch { /* ignore json parse failure */ }
            }

            if (!string.IsNullOrWhiteSpace(cachedUrl))
            {
                _logger.LogInformation("Reusing active PayPro session for Booking {BookingRef} (Payment ID {PaymentId}).",
                    booking.BookingRef, existingActiveTx.Id);

                return new CreatePaymentResponseDto(
                    Success: true,
                    BookingRef: booking.BookingRef,
                    PaymentId: existingActiveTx.Id,
                    Status: "Pending",
                    Amount: existingActiveTx.Amount,
                    Currency: existingActiveTx.Currency,
                    PaymentUrl: cachedUrl,
                    VoucherCode: cachedVoucher,
                    ExpiresAt: existingActiveTx.ExpiresAt ?? booking.PaymentExpiresAt,
                    Message: "Active PayPro checkout session retrieved."
                );
            }
        }

        // Call PayPro V2 Create Order
        var orderNumber = booking.BookingRef;
        var orderResult = await _payProClient.CreateOrderAsync(
            orderNumber: orderNumber,
            amount: booking.TotalAmount,
            customerName: booking.CustomerName,
            customerEmail: booking.CustomerEmail,
            customerPhone: booking.CustomerPhone,
            dueDate: booking.PaymentExpiresAt,
            returnUrl: returnUrl,
            cancellationToken: cancellationToken);

        string paymentUrl = orderResult.Click2PayUrl ?? string.Empty;
        string voucherCode = orderResult.ConnectPayId ?? orderResult.PayProId ?? string.Empty;

        if (!orderResult.IsSuccess || (string.IsNullOrWhiteSpace(paymentUrl) && string.IsNullOrWhiteSpace(voucherCode)))
        {
            _logger.LogError("PayPro V2 order creation failed for Booking {BookingRef}: {Description}", booking.BookingRef, orderResult.Description);
            throw new InvalidOperationException($"Unable to initiate PayPro payment: {orderResult.Description}");
        }

        var internalRef = $"TXN-EVL-{RandomNumberGenerator.GetInt32(100000, 1000000)}";
        var transaction = new PaymentTransaction
        {
            BookingId = booking.Id,
            Provider = "PayPro",
            ProviderTransactionId = voucherCode,
            ProviderOrderId = orderNumber,
            PaymentMethod = paymentMethod ?? "paypro",
            Amount = booking.TotalAmount,
            Currency = "PKR",
            Status = PaymentStatus.Pending,
            InternalReference = internalRef,
            ProviderReference = voucherCode,
            ExpiresAt = booking.PaymentExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(30),
            MetadataJson = JsonSerializer.Serialize(new
            {
                bookingRef = booking.BookingRef,
                click2Pay = paymentUrl,
                voucherCode = voucherCode,
                billUrl = orderResult.BillUrl,
                environment = CurrentOptions.Environment
            })
        };

        _context.PaymentTransactions.Add(transaction);

        // Ensure an Order record exists in the PayPro module's Orders table so that
        // the IPN webhook (PayProCallbackController) and ReconciliationService can
        // resolve it by BookingRef/OrderNumber without returning "03: No records found".
        var existingOrder = await _payProDbContext.Orders
            .FirstOrDefaultAsync(o => o.OrderNumber == orderNumber, cancellationToken);

        if (existingOrder == null)
        {
            var order = new Modules.PayPro.Entities.Order
            {
                OrderNumber = orderNumber,
                BookingId = booking.Id,
                Amount = booking.TotalAmount,
                PayProId = string.IsNullOrWhiteSpace(voucherCode) ? null : voucherCode,
                Click2PayUrl = string.IsNullOrWhiteSpace(paymentUrl) ? null : paymentUrl,
                Status = Modules.PayPro.Entities.OrderStatus.Pending,
                IssueDate = DateTime.UtcNow.Date,
                DueDate = (booking.PaymentExpiresAt?.DateTime ?? DateTime.UtcNow.AddMinutes(30)).ToUniversalTime().Date
            };
            _payProDbContext.Orders.Add(order);
        }
        else if (existingOrder.Status != Modules.PayPro.Entities.OrderStatus.Paid)
        {
            // Refresh payment URL / PayProId if they were empty on an existing pending order
            existingOrder.PayProId ??= string.IsNullOrWhiteSpace(voucherCode) ? null : voucherCode;
            existingOrder.Click2PayUrl ??= string.IsNullOrWhiteSpace(paymentUrl) ? null : paymentUrl;
            existingOrder.UpdatedAtUtc = DateTime.UtcNow;
        }

        await _context.SaveChangesAsync(cancellationToken);
        if (!ReferenceEquals(_context, _payProDbContext))
        {
            await _payProDbContext.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("Created new PayPro PaymentTransaction {PaymentId} for Booking {BookingRef}. Amount: {Amount} PKR.",
            transaction.Id, booking.BookingRef, booking.TotalAmount);

        return new CreatePaymentResponseDto(
            Success: true,
            BookingRef: booking.BookingRef,
            PaymentId: transaction.Id,
            Status: "Pending",
            Amount: booking.TotalAmount,
            Currency: "PKR",
            PaymentUrl: paymentUrl,
            VoucherCode: voucherCode,
            ExpiresAt: transaction.ExpiresAt,
            Message: "PayPro checkout session created successfully."
        );
    }

    /// <inheritdoc />
    public async Task<PaymentStatusResponseDto> GetPaymentStatusAsync(
        string bookingRef,
        int? paymentId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Bookings
            .AsSplitQuery()
            .Include(b => b.TicketTier)
            .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
            .Include(b => b.PaymentTransactions)
            .Where(b => !b.IsDeleted);

        Booking? booking;
        if (paymentId.HasValue && paymentId.Value > 0)
        {
            booking = await query.FirstOrDefaultAsync(b => b.PaymentTransactions.Any(pt => pt.Id == paymentId.Value), cancellationToken);
        }
        else
        {
            booking = await query.FirstOrDefaultAsync(b => b.BookingRef == bookingRef, cancellationToken);
        }

        if (booking is null)
            throw new KeyNotFoundException($"Booking or payment not found.");

        var tx = booking.PaymentTransactions
            .OrderByDescending(pt => pt.CreatedAt)
            .FirstOrDefault();

        // If already confirmed, return status immediately
        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            return BuildStatusResponse(booking, tx, isPaid: true);
        }

        // Reconcile with PayPro V2
        var statusResult = await _payProClient.QueryOrderStatusAsync(
            orderNumber: booking.BookingRef,
            payProId: tx?.ProviderTransactionId,
            cancellationToken: cancellationToken);

        if (statusResult.IsSuccess && (statusResult.Status is "PAID" or "SETTLED" or "SUCCESS"))
        {
            // Amount integrity validation
            if (statusResult.AmountPaid > 0 && statusResult.AmountPaid < booking.TotalAmount)
            {
                _logger.LogError("PayPro reported payment of PKR {Paid}, but required amount is PKR {Total} for Booking {BookingRef}.",
                    statusResult.AmountPaid, booking.TotalAmount, booking.BookingRef);
            }
            else
            {
                await ApplySuccessfulPaymentAsync(booking, tx, statusResult.DatePaid ?? DateTimeOffset.UtcNow, cancellationToken);
                return BuildStatusResponse(booking, tx, isPaid: true);
            }
        }

        return BuildStatusResponse(booking, tx, isPaid: false);
    }

    /// <inheritdoc />
    public async Task<PayProCheckoutResponseDto> CreateInvoiceAsync(
        Booking booking,
        PaymentConfig paymentConfig,
        string? returnUrl,
        CancellationToken cancellationToken = default)
    {
        var result = await CreatePaymentAsync(
            bookingRef: booking.BookingRef,
            paymentMethod: paymentConfig.PaymentMethod,
            returnUrl: returnUrl,
            cancellationToken: cancellationToken);

        return new PayProCheckoutResponseDto(
            Success: result.Success,
            BookingRef: result.BookingRef,
            PaymentMethod: paymentConfig.PaymentMethod,
            TotalAmount: result.Amount,
            Currency: result.Currency,
            InvoiceId: result.VoucherCode,
            ConnectUrl: result.PaymentUrl,
            OtcVoucherCode: result.VoucherCode,
            ExpiresAt: result.ExpiresAt,
            Message: result.Message,
            PaymentId: result.PaymentId
        );
    }

    /// <inheritdoc />
    public async Task<PayProIpnResponseDto> ProcessIpnCallbackAsync(
        PayProIpnRequestDto ipnDto,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ipnDto.BookingRef) && string.IsNullOrWhiteSpace(ipnDto.InvoiceId))
        {
            _logger.LogWarning("Rejected PayPro IPN callback: missing BookingRef and InvoiceId.");
            return new PayProIpnResponseDto(false, "REJECTED", "Missing booking reference or invoice identifier.");
        }

        var booking = await _context.Bookings
            .AsSplitQuery()
            .Include(b => b.TicketTier)
            .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
            .Include(b => b.PaymentTransactions)
            .FirstOrDefaultAsync(b =>
                (b.BookingRef == ipnDto.BookingRef ||
                 b.PaymentTransactions.Any(pt => pt.ProviderTransactionId == ipnDto.InvoiceId || pt.ProviderOrderId == ipnDto.BookingRef))
                && !b.IsDeleted,
                cancellationToken);

        if (booking is null)
        {
            _logger.LogWarning("Rejected PayPro IPN: Booking ref '{BookingRef}' (Invoice: '{InvoiceId}') not found.",
                ipnDto.BookingRef, ipnDto.InvoiceId);
            return new PayProIpnResponseDto(false, "NOT_FOUND", "Booking not found.");
        }

        // IDEMPOTENCY CHECK: If already paid, return 200 OK immediately
        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            _logger.LogInformation("PayPro IPN duplicate callback received for already-paid Booking {BookingRef}.", booking.BookingRef);
            return new PayProIpnResponseDto(true, "ALREADY_PROCESSED", "Booking is already paid and confirmed.");
        }

        var statusStr = ipnDto.Status?.Trim().ToUpperInvariant() ?? "UNKNOWN";
        var isPaidStatus = statusStr is "PAID" or "SUCCESS" or "SETTLED";

        if (!isPaidStatus)
        {
            _logger.LogWarning("PayPro IPN reported non-success status '{Status}' for Booking {BookingRef}.", statusStr, booking.BookingRef);
            return new PayProIpnResponseDto(false, statusStr, $"Payment was not successful (Status: {statusStr}).");
        }

        // AMOUNT INTEGRITY CHECK
        if (ipnDto.AmountPaid > 0 && ipnDto.AmountPaid < booking.TotalAmount)
        {
            _logger.LogError("PayPro IPN amount mismatch for Booking {BookingRef}: expected PKR {ExpectedAmount}, received PKR {AmountPaid}.",
                booking.BookingRef, booking.TotalAmount, ipnDto.AmountPaid);

            return new PayProIpnResponseDto(false, "AMOUNT_MISMATCH",
                $"Amount paid ({ipnDto.AmountPaid}) is less than required amount ({booking.TotalAmount}).");
        }

        // Verify status server-side against PayPro API (never bypass in Production)
        var statusResult = await _payProClient.QueryOrderStatusAsync(
            orderNumber: booking.BookingRef,
            payProId: ipnDto.InvoiceId,
            cancellationToken: cancellationToken);

        if (!statusResult.IsSuccess)
        {
            if (!AllowDemoBypass)
            {
                _logger.LogError("PayPro IPN callback rejected: Remote status query failed for Order {OrderNumber}.", booking.BookingRef);
                return new PayProIpnResponseDto(false, "VERIFICATION_FAILED", "Upstream payment provider verification failed.");
            }
        }
        else
        {
            var remoteStatus = statusResult.Status?.Trim().ToUpperInvariant() ?? "UNKNOWN";
            if (remoteStatus is not ("PAID" or "SETTLED" or "SUCCESS"))
            {
                _logger.LogWarning("PayPro IPN rejected for Booking {BookingRef}: PayPro remote status is '{RemoteStatus}', not PAID.",
                    booking.BookingRef, remoteStatus);
                return new PayProIpnResponseDto(false, "PAYMENT_NOT_CONFIRMED",
                    $"PayPro remote verification returned status '{remoteStatus}'.");
            }

            if (statusResult.AmountPaid > 0 && statusResult.AmountPaid < booking.TotalAmount)
            {
                _logger.LogError("PayPro IPN rejected for Booking {BookingRef}: remote AmountPaid {Paid} < TotalAmount {Total}.",
                    booking.BookingRef, statusResult.AmountPaid, booking.TotalAmount);
                return new PayProIpnResponseDto(false, "AMOUNT_MISMATCH",
                    $"Verified PayPro amount ({statusResult.AmountPaid}) is less than required amount ({booking.TotalAmount}).");
            }
        }

        if (booking.State is BookingState.Expired or BookingState.Cancelled or BookingState.Rejected or BookingState.Refunded)
        {
            _logger.LogCritical(
                "LATE_PAYMENT_ANOMALY: PayPro confirmed payment for Booking {BookingRef} currently in state {State}. Manual refund or re-allocation required.",
                booking.BookingRef, booking.State);
            return new PayProIpnResponseDto(false, "LATE_PAYMENT_REQUIRES_REVIEW",
                $"Booking '{booking.BookingRef}' is in '{booking.State}' state and cannot be auto-confirmed.");
        }

        var tx = booking.PaymentTransactions.FirstOrDefault(pt => pt.ProviderTransactionId == ipnDto.InvoiceId || pt.ProviderOrderId == booking.BookingRef);
        await ApplySuccessfulPaymentAsync(booking, tx, statusResult.DatePaid ?? ipnDto.PaymentDate ?? DateTimeOffset.UtcNow, cancellationToken, ipnDto.InvoiceId);

        return new PayProIpnResponseDto(true, "PAID", "Payment confirmed and tickets issued successfully.");
    }

    /// <inheritdoc />
    public async Task<bool> VerifyInvoiceStatusAsync(
        string invoiceId,
        decimal expectedAmount,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(invoiceId)) return false;

        var result = await _payProClient.QueryOrderStatusAsync(
            orderNumber: invoiceId,
            payProId: invoiceId,
            cancellationToken: cancellationToken);

        if (!result.IsSuccess)
        {
            return AllowDemoBypass;
        }

        var remoteStatus = result.Status?.Trim().ToUpperInvariant() ?? "UNKNOWN";
        if (remoteStatus is not ("PAID" or "SETTLED" or "SUCCESS"))
            return false;

        if (expectedAmount > 0 && result.AmountPaid > 0 && result.AmountPaid < expectedAmount)
        {
            _logger.LogError("VerifyInvoiceStatusAsync amount mismatch for Invoice {InvoiceId}: expected {Expected}, got {Paid}.",
                invoiceId, expectedAmount, result.AmountPaid);
            return false;
        }

        return true;
    }

    private async Task ApplySuccessfulPaymentAsync(
        Booking booking,
        PaymentTransaction? tx,
        DateTimeOffset paidAt,
        CancellationToken cancellationToken,
        string? fallbackProviderTxId = null)
    {
        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            _logger.LogInformation("Booking {BookingRef} is already marked as Paid (idempotency guard).", booking.BookingRef);
            return;
        }

        if (booking.State is BookingState.Expired or BookingState.Cancelled or BookingState.Rejected or BookingState.Refunded)
        {
            _logger.LogCritical(
                "LATE_PAYMENT_ANOMALY: Refusing to auto-confirm Booking {BookingRef} in state {State}.",
                booking.BookingRef, booking.State);
            throw new InvalidStateTransitionException(
                nameof(Booking),
                booking.State.ToString(),
                BookingState.Confirmed.ToString(),
                BookingStateMachine.TriggerPayProSuccess,
                $"Cannot confirm late PayPro payment for Booking '{booking.BookingRef}' in state '{booking.State}'.");
        }

        booking.PayProSuccess(paidAt, "PayProService");

        // Permanently lock seats to Booked with atomic concurrency guard
        var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
        if (seatIds.Count > 0)
        {
            var bookedRows = await _context.Seats
                .Where(s => seatIds.Contains(s.Id) && (s.Status == SeatStatus.Available || s.Status == SeatStatus.Reserved) && !s.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(seat => seat.Status, SeatStatus.Booked)
                    .SetProperty(seat => seat.State, SeatState.Booked)
                    .SetProperty(seat => seat.UpdatedAt, paidAt), cancellationToken);

            if (bookedRows != seatIds.Count)
            {
                throw new SeatAlreadyBookedException(
                    booking.EventId,
                    seatIds,
                    $"One or more seats for booking '{booking.BookingRef}' were already booked by another transaction.");
            }

            foreach (var bs in booking.BookingSeats)
            {
                bs.Seat?.Book(paidAt);
            }
        }

        if (tx != null)
        {
            tx.MarkPaid(paidAt);
        }
        else
        {
            booking.PaymentTransactions.Add(new PaymentTransaction
            {
                BookingId = booking.Id,
                Provider = "PayPro",
                ProviderTransactionId = !string.IsNullOrWhiteSpace(fallbackProviderTxId) ? fallbackProviderTxId : $"PP-{booking.BookingRef}",
                ProviderOrderId = booking.BookingRef,
                PaymentMethod = booking.PaymentMethod.ToString().ToLowerInvariant(),
                Amount = booking.TotalAmount,
                Currency = "PKR",
                Status = PaymentStatus.Paid,
                InternalReference = $"TXN-EVL-{RandomNumberGenerator.GetInt32(100000, 1000000)}",
                PaidAt = paidAt
            });
        }

        // Keep PayPro module Order table synchronized with Booking payment state
        var payProOrder = await _payProDbContext.Orders
            .FirstOrDefaultAsync(o => o.OrderNumber == booking.BookingRef || (booking.Id > 0 && o.BookingId == booking.Id), cancellationToken);
        if (payProOrder != null &&
            payProOrder.Status != Modules.PayPro.Entities.OrderStatus.Paid &&
            payProOrder.Status != Modules.PayPro.Entities.OrderStatus.Blocked)
        {
            payProOrder.MarkPaid(booking.TotalAmount, booking.PaymentMethod.ToString(), paidAt.UtcDateTime, DateTime.UtcNow);
        }

        if (seatIds.Any() && _cacheService != null)
        {
            await _cacheService.ReleaseSeatsAsync(booking.EventId, seatIds, null);
            await _cacheService.ClearEventCacheAsync(booking.EventId);
        }

        await _context.SaveChangesAsync(cancellationToken);
        if (!ReferenceEquals(_context, _payProDbContext))
        {
            await _payProDbContext.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("Payment confirmed and applied for Booking {BookingRef}. PaymentStatus=Paid, BookingStatus=Confirmed.", booking.BookingRef);

        var seatDtos = booking.BookingSeats
            .Select(bs => new BookingSeatDto(
                bs.SeatId,
                bs.Seat?.Label ?? string.Empty,
                bs.Seat?.Row ?? 0,
                bs.Seat?.Col ?? 0,
                bs.Seat?.Price))
            .ToList();

        var dto = new BookingDto(
            booking.Id,
            booking.EventId,
            booking.Event?.Title ?? "Event",
            booking.TicketTierId,
            booking.TicketTier?.Name ?? "Ticket Tier",
            booking.BookingRef,
            booking.CustomerName,
            booking.CustomerEmail,
            booking.CustomerPhone,
            booking.Quantity,
            booking.UnitPrice,
            booking.TotalAmount,
            booking.Status.ToString(),
            booking.PaymentStatus.ToString(),
            booking.PaymentMethod.ToString(),
            booking.PaidAt,
            booking.CreatedAt,
            seatDtos,
            booking.BankTransactionRef,
            null, null, null, null,
            booking.VerifiedAt,
            booking.PaymentExpiresAt,
            null, null
        );

        // Idempotent ticket notification dispatch using a fresh DI scope so scoped services are not disposed
        _ = Task.Run(async () =>
        {
            try
            {
                if (_scopeFactory != null)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();
                    await notificationService.SendTicketConfirmationEmailAsync(dto);
                }
                else
                {
                    await _notificationService.SendTicketConfirmationEmailAsync(dto);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to dispatch ticket confirmation email for Booking {BookingRef}", booking.BookingRef);
            }
        });
    }

    private static PaymentStatusResponseDto BuildStatusResponse(Booking booking, PaymentTransaction? tx, bool isPaid)
    {
        string? voucherCode = tx?.ProviderTransactionId;
        string? paymentUrl = null;

        if (!string.IsNullOrWhiteSpace(tx?.MetadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(tx.MetadataJson);
                if (doc.RootElement.TryGetProperty("voucherCode", out var vc)) voucherCode = vc.GetString() ?? voucherCode;
                if (doc.RootElement.TryGetProperty("click2Pay", out var c2p)) paymentUrl = c2p.GetString();
            }
            catch { /* ignore */ }
        }

        return new PaymentStatusResponseDto(
            PaymentId: tx?.Id ?? 0,
            BookingRef: booking.BookingRef,
            Status: booking.Status.ToString(),
            PaymentStatus: booking.PaymentStatus.ToString(),
            IsPaid: isPaid,
            TicketReady: isPaid,
            TotalAmount: booking.TotalAmount,
            Currency: "PKR",
            PaymentMethod: tx?.PaymentMethod ?? booking.PaymentMethod.ToString(),
            VoucherCode: voucherCode,
            PaymentUrl: paymentUrl,
            PaidAt: booking.PaidAt,
            ExpiresAt: tx?.ExpiresAt ?? booking.PaymentExpiresAt
        );
    }
}
