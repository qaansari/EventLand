namespace EventLand.Modules.PayPro.Webhooks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using EventLand.Modules.PayPro.Client;
using EventLand.Modules.PayPro.Dtos;
using EventLand.Modules.PayPro.Entities;
using EventLand.Modules.PayPro.Options;
using EventLand.Modules.PayPro.Persistence;
using EventLand.Modules.PayPro.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

[ApiController]
[Route("paypro")]
[AllowAnonymous]
[EnableRateLimiting("paypro-callback")]
public class PayProCallbackController : ControllerBase
{
    private readonly IOrderService _orderService;
    private readonly IPayProDbContext _dbContext;
    private readonly IOptionsMonitor<PayProOptions> _optionsMonitor;
    private readonly ILogger<PayProCallbackController> _logger;
    private readonly IPayProApiClient? _apiClient;

    public PayProCallbackController(
        IOrderService orderService,
        IPayProDbContext dbContext,
        IOptionsMonitor<PayProOptions> optionsMonitor,
        ILogger<PayProCallbackController> logger,
        IPayProApiClient? apiClient = null)
    {
        _orderService = orderService;
        _dbContext = dbContext;
        _optionsMonitor = optionsMonitor;
        _logger = logger;
        _apiClient = apiClient;
    }

    private PayProOptions _options => _optionsMonitor.CurrentValue;

    private static bool SecureCompare(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private static string SerializeRedactedCallback(PayProCallbackRequestDto? dto)
    {
        return JsonSerializer.Serialize(new
        {
            username = "[REDACTED]",
            password = "[REDACTED]",
            csvinvoiceids = dto?.CsvInvoiceIds ?? string.Empty
        });
    }

    /// <summary>
    /// Official PayPro Inbound Webhook API (POST /paypro/uis).
    /// PayPro calls this endpoint whenever payments occur via Banking channel / 1Link / OTC / Card.
    /// </summary>
    [HttpPost("uis")]
    [Consumes("application/json")]
    [Produces("application/json")]
    public async Task<IActionResult> HandlePayProCallback(
        [FromBody] PayProCallbackRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        var ct = HttpContext?.RequestAborted ?? cancellationToken;
        var receivedAt = DateTime.UtcNow;
        var responseItems = new List<PayProCallbackResponseItem>();
        bool isSuccess = false;

        // 0. Fail closed if server callback credentials are not configured
        if (string.IsNullOrWhiteSpace(_options.Username) || string.IsNullOrWhiteSpace(_options.Password))
        {
            _logger.LogError("PayPro callback rejected: server PayPro:Username or PayPro:Password is not configured.");
            responseItems.Add(new PayProCallbackResponseItem("02", "", "User not authorized / service failure"));
            await LogCallbackAsync("{\"error\":\"server_credentials_unconfigured\"}", responseItems, false, receivedAt, ct);
            return Ok(responseItems);
        }

        // 1. Basic payload validation
        if (dto == null || string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
        {
            _logger.LogWarning("PayPro callback rejected: missing or empty credentials in payload.");
            responseItems.Add(new PayProCallbackResponseItem("01", "", "Invalid Data: username and password cannot be empty"));
            await LogCallbackAsync("{\"error\":\"empty_credentials\"}", responseItems, false, receivedAt, ct);
            return Ok(responseItems);
        }

        // 2. Constant-time credential authentication
        var isUsernameValid = SecureCompare(dto.Username, _options.Username);
        var isPasswordValid = SecureCompare(dto.Password, _options.Password);

        if (!isUsernameValid || !isPasswordValid)
        {
            _logger.LogWarning("PayPro callback unauthorized: username or password mismatch.");
            responseItems.Add(new PayProCallbackResponseItem("02", "", "User not authorized / service failure"));
            await LogCallbackAsync(SerializeRedactedCallback(dto), responseItems, false, receivedAt, ct);
            return Ok(responseItems);
        }

        // 3. Parse invoice IDs
        if (string.IsNullOrWhiteSpace(dto.CsvInvoiceIds))
        {
            _logger.LogWarning("PayPro callback: empty csvinvoiceids.");
            responseItems.Add(new PayProCallbackResponseItem("01", "", "Invalid Data: csvinvoiceids is required"));
            await LogCallbackAsync(SerializeRedactedCallback(dto), responseItems, false, receivedAt, ct);
            return Ok(responseItems);
        }

        var invoiceIds = dto.CsvInvoiceIds
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (invoiceIds.Count == 0)
        {
            responseItems.Add(new PayProCallbackResponseItem("01", "", "Invalid Data: no valid invoice IDs parsed"));
            await LogCallbackAsync(SerializeRedactedCallback(dto), responseItems, false, receivedAt, ct);
            return Ok(responseItems);
        }

        // 4. Batch-lookup existing orders once to avoid N+1 database queries
        var matchedOrders = await _dbContext.Orders
            .AsNoTracking()
            .Where(o => invoiceIds.Contains(o.OrderNumber))
            .Select(o => new { o.OrderNumber, o.Status, o.Amount, o.PayProId })
            .ToDictionaryAsync(o => o.OrderNumber, StringComparer.OrdinalIgnoreCase, ct);

        // 5. Process each invoice ID idempotently
        isSuccess = true;
        foreach (var invoiceId in invoiceIds)
        {
            try
            {
                if (!matchedOrders.TryGetValue(invoiceId, out var existingOrder))
                {
                    _logger.LogWarning("PayPro callback: Invoice {InvoiceId} not found in database.", invoiceId);
                    responseItems.Add(new PayProCallbackResponseItem("03", invoiceId, "No records found for that invoice"));
                    continue;
                }

                // Reject blocked or failed orders
                if (existingOrder.Status == OrderStatus.Blocked || existingOrder.Status == OrderStatus.Failed)
                {
                    _logger.LogWarning("PayPro callback rejected: Invoice {InvoiceId} is in {Status} state.", invoiceId, existingOrder.Status);
                    responseItems.Add(new PayProCallbackResponseItem("02", invoiceId, $"Invoice is {existingOrder.Status}"));
                    continue;
                }

                // If already paid, report success idempotently
                if (existingOrder.Status == OrderStatus.Paid)
                {
                    _logger.LogInformation("PayPro callback: Invoice {InvoiceId} is already marked as Paid (idempotent replay).", invoiceId);
                    responseItems.Add(new PayProCallbackResponseItem("00", invoiceId, "Invoice already marked as paid"));
                    continue;
                }

                decimal verifiedAmount = existingOrder.Amount;
                string paymentMode = "PayPro_Callback";
                DateTime datePaid = DateTime.UtcNow;

                // Server-to-server verification against PayPro API in live mode
                if (_apiClient != null && !_options.IsDemo)
                {
                    var remote = await _apiClient.GetGeneralOrderStatusAsync(
                        orderNumber: invoiceId,
                        cpayId: existingOrder.PayProId,
                        cancellationToken: ct);

                    if (!remote.IsSuccess || !remote.IsPaid)
                    {
                        isSuccess = false;
                        _logger.LogWarning("PayPro callback rejected: remote status for Invoice {InvoiceId} is not Paid (Success={Success}, Paid={Paid}).",
                            invoiceId, remote.IsSuccess, remote.IsPaid);
                        responseItems.Add(new PayProCallbackResponseItem("02", invoiceId, "Payment not confirmed by PayPro inquiry"));
                        continue;
                    }

                    if (remote.AmountPaid > 0 && remote.AmountPaid < existingOrder.Amount)
                    {
                        isSuccess = false;
                        _logger.LogError("PayPro callback amount mismatch for Invoice {InvoiceId}: expected {Expected}, got {Paid}.",
                            invoiceId, existingOrder.Amount, remote.AmountPaid);
                        responseItems.Add(new PayProCallbackResponseItem("02", invoiceId, "Amount paid does not match order amount"));
                        continue;
                    }

                    if (remote.AmountPaid > 0) verifiedAmount = remote.AmountPaid;
                    if (!string.IsNullOrWhiteSpace(remote.PaymentVia)) paymentMode = remote.PaymentVia;
                    if (remote.DatePaid.HasValue) datePaid = remote.DatePaid.Value;
                }

                // Mark order as paid
                var marked = await _orderService.MarkOrderPaidAsync(
                    orderNumber: invoiceId,
                    amountPaid: verifiedAmount,
                    paymentMode: paymentMode,
                    datePaid: datePaid,
                    cancellationToken: ct);

                if (marked)
                {
                    _logger.LogInformation("PayPro callback: Successfully marked Invoice {InvoiceId} as Paid.", invoiceId);
                    responseItems.Add(new PayProCallbackResponseItem("00", invoiceId, "Invoice successfully marked as paid"));
                }
                else
                {
                    isSuccess = false;
                    responseItems.Add(new PayProCallbackResponseItem("02", invoiceId, "Service failure processing payment"));
                }
            }
            catch (Exception ex)
            {
                isSuccess = false;
                _logger.LogError(ex, "Exception processing callback for Invoice {InvoiceId}", invoiceId);
                responseItems.Add(new PayProCallbackResponseItem("02", invoiceId, "Service failure processing invoice"));
            }
        }

        // 6. Log callback with redacted credentials to PayProCallbackLogs table
        await LogCallbackAsync(SerializeRedactedCallback(dto), responseItems, isSuccess, receivedAt, ct);

        // Always return 200 OK with the array of status items as expected by PayPro
        return Ok(responseItems);
    }

    private async Task LogCallbackAsync(
        string safeRequestBody,
        IEnumerable<PayProCallbackResponseItem> responseItems,
        bool success,
        DateTime receivedAt,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var log = new PayProCallbackLog
            {
                ReceivedAtUtc = receivedAt,
                RequestBody = safeRequestBody,
                ResponseBody = JsonSerializer.Serialize(responseItems),
                Success = success
            };

            _dbContext.PayProCallbackLogs.Add(log);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist PayProCallbackLog");
        }
    }
}
