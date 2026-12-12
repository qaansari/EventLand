namespace EventLand.Api.Controllers.Admin;

using System.Text;
using EventLand.Api.Extensions;
using EventLand.Application.Common;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/admin/bookings")]
[Authorize(Policy = AppPolicies.RequireOrganizerOrAdmin)]
[Produces("application/json")]
public class AdminBookingsController : ControllerBase
{
    private readonly IAdminService _adminService;

    public AdminBookingsController(IAdminService adminService)
    {
        _adminService = adminService;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<BookingDto>>> GetBookings(
        [FromQuery] int? eventId,
        [FromQuery] string? search,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? paymentStatus = null,
        [FromQuery] bool paidOnly = false)
    {
        bool isAdmin = User.IsAdmin();
        int? organizerId = isAdmin ? null : User.GetOrganizerId();
        if (!isAdmin && !organizerId.HasValue) return Forbid();

        // Organizers may only ever view Paid + Confirmed bookings
        bool enforcePaidOnly = !isAdmin || paidOnly;
        string? effectiveStatusFilter = isAdmin ? paymentStatus : null;

        var bookings = await _adminService.GetBookingsAsync(
            eventId, search, pageNumber, pageSize, organizerId, effectiveStatusFilter, enforcePaidOnly);
        return Ok(bookings);
    }

    [HttpGet("export")]
    [Produces("text/csv")]
    public async Task<IActionResult> ExportBookings(
        [FromQuery] int? eventId,
        [FromQuery] string? search,
        [FromQuery] string? paymentStatus = null,
        [FromQuery] bool paidOnly = false,
        CancellationToken cancellationToken = default)
    {
        bool isAdmin = User.IsAdmin();
        int? organizerId = isAdmin ? null : User.GetOrganizerId();
        if (!isAdmin && !organizerId.HasValue) return Forbid();

        // Organizers may only ever export Paid + Confirmed bookings
        bool enforcePaidOnly = !isAdmin || paidOnly;
        string? effectiveStatusFilter = isAdmin ? paymentStatus : null;

        var rows = await _adminService.GetBookingsForExportAsync(
            eventId, search, organizerId, effectiveStatusFilter, enforcePaidOnly, cancellationToken);

        var sb = new StringBuilder();
        sb.AppendLine("BookingRef,CustomerName,CustomerEmail,CustomerPhone,EventTitle,TicketTier,Quantity,Seats,SubtotalPKR,PlatformFeePKR,ProcessingFeePKR,TotalAmountPKR,PaymentMethod,PaymentStatus,BookingStatus,GatewayRef,CheckInStatus,PaidAtUtc,CreatedAtUtc");

        foreach (var b in rows)
        {
            var seats = b.SelectedSeats is { Count: > 0 }
                ? string.Join("; ", b.SelectedSeats.Select(s => s.SeatLabel))
                : "General Admission";
            var gatewayRef = b.ProviderTransactionId ?? b.BankTransactionRef ?? "";
            var checkInStatus = b.IsCheckedIn ? "Checked-in" : "Not Checked-in";

            sb.AppendLine(string.Join(",",
                EscapeCsvCell(b.BookingRef),
                EscapeCsvCell(b.CustomerName),
                EscapeCsvCell(b.CustomerEmail),
                EscapeCsvCell(b.CustomerPhone),
                EscapeCsvCell(b.EventTitle),
                EscapeCsvCell(b.TicketTierName),
                EscapeCsvCell(b.Quantity.ToString()),
                EscapeCsvCell(seats),
                EscapeCsvCell(b.SubtotalAmount.ToString("0.00")),
                EscapeCsvCell(b.PlatformFee.ToString("0.00")),
                EscapeCsvCell(b.PaymentProcessingFee.ToString("0.00")),
                EscapeCsvCell(b.TotalAmount.ToString("0.00")),
                EscapeCsvCell(b.PaymentMethod),
                EscapeCsvCell(b.PaymentStatus),
                EscapeCsvCell(b.Status),
                EscapeCsvCell(gatewayRef),
                EscapeCsvCell(checkInStatus),
                EscapeCsvCell(b.PaidAt?.ToString("O") ?? ""),
                EscapeCsvCell(b.CreatedAt.ToString("O"))
            ));
        }

        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var payload = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, payload, 0, bom.Length);
        Buffer.BlockCopy(body, 0, payload, bom.Length, body.Length);

        var scopeLabel = enforcePaidOnly ? "paid_tickets" : "all_bookings";
        var fileName = $"eventland_{scopeLabel}_{DateTime.UtcNow:yyyyMMdd_HHmm}.csv";
        return File(payload, "text/csv; charset=utf-8", fileName);
    }

    private static string EscapeCsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";

        // Neutralize Excel/Sheets formula injection (=, +, -, @, tab, CR)
        var sanitized = value;
        if (sanitized[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }

        return $"\"{sanitized.Replace("\"", "\"\"")}\"";
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<BookingDto>> GetBookingById(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        var booking = await _adminService.GetBookingByIdAsync(id, scopedOrgId);
        if (booking is null) return NotFound(new { message = $"Booking '{id}' not found." });

        return Ok(booking);
    }

    [HttpPut("{id:int}/status")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult<BookingDto>> UpdateBookingStatus(int id, [FromBody] UpdateBookingStatusDto dto)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.UpdateBookingStatusAsync(id, dto, scopedOrgId);
            return Ok(updated);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult> DeleteBooking(int id)
    {
        var success = await _adminService.DeleteBookingAsync(id);
        if (!success) return NotFound();
        return NoContent();
    }
}
