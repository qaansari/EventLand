namespace EventLand.Infrastructure.Services;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EventLand.Application.Common.Interfaces;
using EventLand.Application.Interfaces;
using EventLand.Domain.Entities;
using EventLand.Domain.Enums;
using EventLand.Domain.Exceptions;
using EventLand.Domain.StateMachines;
using EventLand.Modules.PayPro.Entities;
using EventLand.Modules.PayPro.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

/// <summary>
/// Bridge handler executing domain side effects when a PayPro order is marked Paid.
/// Confirms the linked booking, finalizes seats, updates payment transactions, and issues digital tickets.
/// </summary>
public class PayProBookingPaidHandler : IPayProOrderPaidHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IBookingService _bookingService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<PayProBookingPaidHandler> _logger;
    private readonly EventLand.Application.Common.EventLandTelemetry? _telemetry;
    private readonly ICacheService? _cacheService;

    public PayProBookingPaidHandler(
        IApplicationDbContext context,
        IBookingService bookingService,
        INotificationService notificationService,
        ILogger<PayProBookingPaidHandler> logger,
        EventLand.Application.Common.EventLandTelemetry? telemetry = null,
        ICacheService? cacheService = null)
    {
        _context = context;
        _bookingService = bookingService;
        _notificationService = notificationService;
        _logger = logger;
        _telemetry = telemetry;
        _cacheService = cacheService;
    }

    public async Task OnOrderPaidAsync(Order order, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Processing PayProBookingPaidHandler for Order {OrderNumber} (PayProId {PayProId})",
            order.OrderNumber, order.PayProId);

        // Find linked booking either by explicit BookingId or by matching BookingRef == OrderNumber
        var booking = await _context.Bookings
            .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
            .Include(b => b.PaymentTransactions)
            .FirstOrDefaultAsync(b => (!b.IsDeleted) &&
                                      ((order.BookingId.HasValue && b.Id == order.BookingId.Value) ||
                                       b.BookingRef == order.OrderNumber),
                cancellationToken);

        if (booking == null)
        {
            _logger.LogInformation("No direct booking found for PayPro Order {OrderNumber}. Order paid recorded.", order.OrderNumber);
            return;
        }

        // Idempotency: skip if booking is already marked Paid
        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            _logger.LogInformation("Booking {BookingRef} is already marked as Paid. Skipping side effects.", booking.BookingRef);
            _telemetry?.RecordWebhookDuplicate("PayPro", order.OrderNumber);
            return;
        }

        if (booking.State is BookingState.Expired or BookingState.Cancelled or BookingState.Rejected or BookingState.Refunded)
        {
            _logger.LogCritical(
                "LATE_PAYMENT_ANOMALY: Refusing to auto-confirm Booking {BookingRef} in state {State} via PayPro webhook/reconciliation.",
                booking.BookingRef, booking.State);
            throw new InvalidStateTransitionException(
                nameof(Booking),
                booking.State.ToString(),
                BookingState.Confirmed.ToString(),
                BookingStateMachine.TriggerPayProSuccess,
                $"Cannot confirm late PayPro payment for Booking '{booking.BookingRef}' in state '{booking.State}'.");
        }

        var now = DateTimeOffset.UtcNow;

        booking.PayProSuccess(now, "PayProWebhook", order.PayProId ?? order.OrderNumber);
        _telemetry?.RecordBookingTransition("PaymentProcessing", "Confirmed", true);
        if (order.DatePaid.HasValue)
        {
            booking.PaidAt = new DateTimeOffset(order.DatePaid.Value, TimeSpan.Zero);
        }
        booking.VerifiedAt = now;

        // Permanently confirm reserved seats with atomic concurrency guard
        var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
        if (seatIds.Count > 0)
        {
            var bookedRows = await _context.Seats
                .Where(s => seatIds.Contains(s.Id) && (s.Status == SeatStatus.Available || s.Status == SeatStatus.Reserved) && !s.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(seat => seat.Status, SeatStatus.Booked)
                    .SetProperty(seat => seat.State, SeatState.Booked)
                    .SetProperty(seat => seat.UpdatedAt, now), cancellationToken);

            if (bookedRows != seatIds.Count)
            {
                throw new SeatAlreadyBookedException(
                    booking.EventId,
                    seatIds,
                    $"One or more seats for booking '{booking.BookingRef}' were already booked by another transaction.");
            }

            foreach (var bs in booking.BookingSeats)
            {
                bs.Seat?.Book(now);
            }
        }

        // Record or update PaymentTransaction
        var existingTx = booking.PaymentTransactions.FirstOrDefault(pt => pt.Status == PaymentStatus.Pending);
        if (existingTx != null)
        {
            existingTx.MarkPaid(now, order.PayProId, order.OrderNumber, order.PaymentMode ?? "PayPro", order.RawCreateResponse);
        }
        else
        {
            _context.PaymentTransactions.Add(new PaymentTransaction
            {
                BookingId = booking.Id,
                Provider = "paypro",
                ProviderTransactionId = order.PayProId,
                ProviderOrderId = order.OrderNumber,
                PaymentMethod = order.PaymentMode ?? "paypro",
                Amount = order.AmountPaid ?? order.Amount,
                Currency = "PKR",
                Status = PaymentStatus.Paid,
                InternalReference = $"TXN-{booking.BookingRef}",
                ProviderReference = order.PayProId,
                PaidAt = now,
                RawProviderResponse = order.RawCreateResponse
            });
        }

        await _context.SaveChangesAsync(cancellationToken);

        if (seatIds.Count > 0 && _cacheService != null)
        {
            await _cacheService.ReleaseSeatsAsync(booking.EventId, seatIds, null);
            await _cacheService.ClearEventCacheAsync(booking.EventId);
        }

        // Send confirmation email / e-ticket
        try
        {
            var bookingDto = await _bookingService.GetBookingByIdAsync(booking.Id);
            if (bookingDto != null)
            {
                await _notificationService.SendTicketConfirmationEmailAsync(bookingDto);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send confirmation email for Booking {BookingRef}", booking.BookingRef);
        }

        _logger.LogInformation("Successfully finalized Booking {BookingRef} from PayPro payment.", booking.BookingRef);
    }
}
