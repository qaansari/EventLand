namespace EventLand.Infrastructure.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EventLand.Application.Common.Models;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Production-ready PayPro API V2 client adhering to the official PayPro V2 contract.
/// Thread-safe token caching (with stampede protection &amp; 401 refresh retry),
/// connection-pooled HttpClient compatibility, and zero secret/PII logging.
/// </summary>
public class PayProClient : IPayProClient, IDisposable
{
    private static readonly JsonSerializerOptions ExactCaseJsonOptions = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly IOptionsMonitor<PayProOptions> _optionsMonitor;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<PayProClient> _logger;
    private readonly SemaphoreSlim _authSemaphore = new(1, 1);
    private readonly IDisposable? _optionsChangeListener;
    private bool _disposed;

    public PayProClient(
        HttpClient httpClient,
        IOptionsMonitor<PayProOptions> optionsMonitor,
        IMemoryCache memoryCache,
        ILogger<PayProClient> logger)
    {
        _httpClient = httpClient;
        _optionsMonitor = optionsMonitor;
        _memoryCache = memoryCache;
        _logger = logger;

        if (_httpClient.Timeout == TimeSpan.FromSeconds(100))
        {
            _httpClient.Timeout = TimeSpan.FromSeconds(15);
        }

        _optionsChangeListener = _optionsMonitor.OnChange((_, _) => InvalidateToken());
    }

    private PayProOptions CurrentOptions => _optionsMonitor.CurrentValue;

    private string TokenCacheKey
    {
        get
        {
            var opts = CurrentOptions;
            var identity = $"{opts.GetNormalizedBaseUrl()}|{opts.ClientId}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
            return $"PayPro_V2_Auth_Token_{hash}";
        }
    }

    private void InvalidateToken()
    {
        _memoryCache.Remove(TokenCacheKey);
        _logger.LogInformation("PayPro V2 auth token cache invalidated.");
    }

    /// <inheritdoc />
    public Task<string?> GetAuthTokenAsync(CancellationToken cancellationToken = default) =>
        GetAuthTokenAsync(forceRefresh: false, cancellationToken);

    private async Task<string?> GetAuthTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var cacheKey = TokenCacheKey;
        if (!forceRefresh && _memoryCache.TryGetValue(cacheKey, out string? cachedToken) && !string.IsNullOrWhiteSpace(cachedToken))
        {
            return cachedToken;
        }

        await _authSemaphore.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _memoryCache.TryGetValue(cacheKey, out cachedToken) && !string.IsNullOrWhiteSpace(cachedToken))
            {
                return cachedToken;
            }

            var opts = CurrentOptions;
            var (isValid, missingKeys) = opts.Validate();
            if (!isValid)
            {
                _logger.LogWarning("PayPro V2 authentication skipped: configuration is incomplete [{MissingKeys}].", string.Join(", ", missingKeys));
                return null;
            }

            var baseUrl = opts.GetNormalizedBaseUrl();
            var authUrl = $"{baseUrl}/v2/ppro/auth";

            var payload = new
            {
                clientid = opts.ClientId,
                clientsecret = opts.ClientSecret
            };

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, authUrl)
                {
                    Content = JsonContent.Create(payload, options: ExactCaseJsonOptions)
                };

                using var response = await _httpClient.SendAsync(request, cancellationToken);
                string? token = null;
                int expiryMinutes = 1440; // PayPro default 24h token TTL

                // 1. Check response headers ("Token" / "token" and "TokenExpiry")
                if (response.Headers.TryGetValues("Token", out var tokenVals) ||
                    response.Headers.TryGetValues("token", out tokenVals))
                {
                    token = tokenVals.FirstOrDefault();
                }

                if (response.Headers.TryGetValues("TokenExpiry", out var expiryVals) ||
                    response.Headers.TryGetValues("tokenexpiry", out expiryVals))
                {
                    var rawExp = expiryVals.FirstOrDefault();
                    if (int.TryParse(rawExp, out var parsedExp) && parsedExp > 0)
                    {
                        expiryMinutes = parsedExp;
                    }
                }

                // 2. Check JSON response body if token wasn't in header
                if (string.IsNullOrWhiteSpace(token) && response.IsSuccessStatusCode)
                {
                    try
                    {
                        var doc = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                        if (doc.ValueKind == JsonValueKind.Object)
                        {
                            if (doc.TryGetProperty("Token", out var tProp) || doc.TryGetProperty("token", out tProp))
                            {
                                token = tProp.GetString();
                            }
                            if ((doc.TryGetProperty("TokenExpiry", out var expProp) || doc.TryGetProperty("tokenexpiry", out expProp)) &&
                                expProp.TryGetInt32(out var bodyExp) && bodyExp > 0)
                            {
                                expiryMinutes = bodyExp;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not parse PayPro auth body as JSON.");
                    }
                }

                if (!string.IsNullOrWhiteSpace(token))
                {
                    // Refresh proactively at 90% of token TTL (or 55 min minimum for short-lived tokens)
                    var cacheMinutes = expiryMinutes <= 60
                        ? Math.Max(5, (int)(expiryMinutes * 0.90))
                        : Math.Min((int)(expiryMinutes * 0.90), expiryMinutes - 15);
                    _memoryCache.Set(cacheKey, token, TimeSpan.FromMinutes(Math.Max(5, cacheMinutes)));
                    _logger.LogInformation("Successfully acquired PayPro V2 session token (Cached for {Minutes} minutes).", Math.Max(5, cacheMinutes));
                    return token;
                }

                _logger.LogWarning("PayPro V2 auth endpoint returned HTTP {StatusCode} without a token.", (int)response.StatusCode);
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception occurred while calling PayPro V2 auth endpoint.");
                return null;
            }
        }
        finally
        {
            _authSemaphore.Release();
        }
    }

    private async Task<HttpResponseMessage?> SendWithAuthRetryAsync(
        Func<string?, HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        var token = await GetAuthTokenAsync(forceRefresh: false, cancellationToken);
        if (string.IsNullOrWhiteSpace(token) && !CurrentOptions.IsDemo)
        {
            return null;
        }

        using var request = requestFactory(token);
        var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            _logger.LogWarning("PayPro V2 returned HTTP 401. Invalidating cached token and retrying once.");
            InvalidateToken();

            var freshToken = await GetAuthTokenAsync(forceRefresh: true, cancellationToken);
            if (string.IsNullOrWhiteSpace(freshToken))
            {
                return null;
            }

            using var retryRequest = requestFactory(freshToken);
            return await _httpClient.SendAsync(retryRequest, cancellationToken);
        }

        return response;
    }

    private static DateTimeOffset GetPakistanTime(DateTimeOffset utcTime)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi");
            return TimeZoneInfo.ConvertTime(utcTime, tz);
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("Pakistan Standard Time");
                return TimeZoneInfo.ConvertTime(utcTime, tz);
            }
            catch (TimeZoneNotFoundException)
            {
                return utcTime.ToOffset(TimeSpan.FromHours(5));
            }
        }
    }

    private static string CleanPakistaniPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;

        Span<char> buffer = stackalloc char[16];
        int count = 0;
        foreach (char c in phone)
        {
            if (char.IsDigit(c))
            {
                if (count >= buffer.Length) break;
                buffer[count++] = c;
            }
        }

        var digits = buffer[..count];
        if (digits.Length == 13 && digits.StartsWith("9203"))
            return new string(digits[2..]);
        if (digits.Length == 12 && digits.StartsWith("923"))
            return string.Concat("0", digits[2..]);
        if (digits.Length == 11 && digits.StartsWith("03"))
            return new string(digits);
        if (digits.Length == 10 && digits[0] == '3')
            return string.Concat("0", digits);
        if (digits.Length == 11)
            return new string(digits);
        return string.Empty;
    }

    /// <inheritdoc />
    public async Task<PayProCreateOrderResult> CreateOrderAsync(
        string orderNumber,
        decimal amount,
        string customerName,
        string customerEmail,
        string customerPhone,
        DateTimeOffset? dueDate,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        var opts = CurrentOptions;
        var baseUrl = opts.GetNormalizedBaseUrl();
        var orderUrl = $"{baseUrl}/v2/ppro/co";

        var pktNow = GetPakistanTime(DateTimeOffset.UtcNow);
        var issueDateStr = pktNow.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        // Use +1 day PKT for PayPro OrderDueDate so same-day midnight boundaries never cause premature expiry;
        // EventLand enforces the strict 30-minute hold via Booking.PaymentExpiresAt and OrderExpireAfterSeconds.
        var dueDateStr = pktNow.AddDays(1).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var normalizedAmount = Math.Round(amount, 0, MidpointRounding.AwayFromZero);

        // Exact V2 Request Structure: Array of 2 JSON objects
        var payload = new object[]
        {
            new { MerchantId = opts.Username },
            new
            {
                OrderNumber = orderNumber,
                OrderAmount = normalizedAmount.ToString("0.00", CultureInfo.InvariantCulture),
                OrderDueDate = dueDateStr,
                OrderType = "Service",
                IssueDate = issueDateStr,
                OrderExpireAfterSeconds = "1800",
                CustomerName = string.IsNullOrWhiteSpace(customerName) ? "Customer" : customerName.Trim(),
                CustomerMobile = CleanPakistaniPhone(customerPhone),
                CustomerEmail = customerEmail ?? "",
                CustomerAddress = "Pakistan",
                Ecommerce_return_url = !string.IsNullOrWhiteSpace(returnUrl) ? returnUrl.Trim() : (opts.ReturnUrl?.Trim() ?? string.Empty)
            }
        };

        try
        {
            using var response = await SendWithAuthRetryAsync(token =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, orderUrl)
                {
                    Content = JsonContent.Create(payload, options: ExactCaseJsonOptions)
                };
                if (!string.IsNullOrWhiteSpace(token))
                {
                    req.Headers.Add("Token", token);
                }
                return req;
            }, cancellationToken);

            if (response is null)
            {
                return new PayProCreateOrderResult(
                    IsSuccess: false,
                    Status: "AUTH_FAILED",
                    OrderNumber: orderNumber,
                    PayProId: null,
                    ConnectPayId: null,
                    Click2PayUrl: null,
                    BillUrl: null,
                    OrderAmount: amount,
                    Description: "PayPro gateway authentication failed."
                );
            }

            var contentString = await response.Content.ReadAsStringAsync(cancellationToken);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "unknown";

            if (!response.IsSuccessStatusCode)
            {
                var snippet = contentString.Length > 200 ? contentString[..200] : contentString;
                _logger.LogWarning("PayPro V2 create order failed with HTTP {StatusCode} ({ContentType}) for {OrderNumber}: {Snippet}",
                    (int)response.StatusCode, contentType, orderNumber, snippet);
                return new PayProCreateOrderResult(
                    IsSuccess: false,
                    Status: "HTTP_ERROR",
                    OrderNumber: orderNumber,
                    PayProId: null,
                    ConnectPayId: null,
                    Click2PayUrl: null,
                    BillUrl: null,
                    OrderAmount: amount,
                    Description: $"PayPro API error (HTTP {response.StatusCode})"
                );
            }

            // Parse response: Expected array [ { "Status": "00" }, { "Click2Pay": "...", ... } ]
            using var doc = JsonDocument.Parse(contentString);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                var status = first.TryGetProperty("Status", out var sProp) ? sProp.GetString() ?? "" : "";

                _logger.LogInformation("PayPro V2 create order HTTP {StatusCode} Status={PayProStatus} for {OrderNumber}.",
                    (int)response.StatusCode, status, orderNumber);

                if (status == "00" && doc.RootElement.GetArrayLength() > 1)
                {
                    var second = doc.RootElement[1];
                    var click2Pay = second.TryGetProperty("Click2Pay", out var c2p) ? c2p.GetString() : null;
                    var payProId = second.TryGetProperty("PayProId", out var ppi) ? ppi.GetString() : null;
                    var connectPayId = second.TryGetProperty("ConnectPayId", out var cpi) ? cpi.GetString() : null;
                    var billUrl = second.TryGetProperty("BillUrl", out var bu) ? bu.GetString() : null;
                    var desc = second.TryGetProperty("Description", out var d) ? d.GetString() : null;

                    return new PayProCreateOrderResult(
                        IsSuccess: true,
                        Status: "00",
                        OrderNumber: orderNumber,
                        PayProId: payProId ?? connectPayId,
                        ConnectPayId: connectPayId ?? payProId,
                        Click2PayUrl: click2Pay,
                        BillUrl: billUrl,
                        OrderAmount: amount,
                        Description: desc ?? "Order created successfully"
                    );
                }

                var failDesc = doc.RootElement.GetArrayLength() > 1 && doc.RootElement[1].TryGetProperty("Description", out var fd)
                    ? fd.GetString()
                    : $"Status {status}";

                return new PayProCreateOrderResult(
                    IsSuccess: false,
                    Status: status,
                    OrderNumber: orderNumber,
                    PayProId: null,
                    ConnectPayId: null,
                    Click2PayUrl: null,
                    BillUrl: null,
                    OrderAmount: amount,
                    Description: failDesc
                );
            }

            return new PayProCreateOrderResult(
                IsSuccess: false,
                Status: "INVALID_RESPONSE",
                OrderNumber: orderNumber,
                PayProId: null,
                ConnectPayId: null,
                Click2PayUrl: null,
                BillUrl: null,
                OrderAmount: amount,
                Description: "Unexpected response format from PayPro"
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to call PayPro V2 create order for {OrderNumber}.", orderNumber);
            return new PayProCreateOrderResult(
                IsSuccess: false,
                Status: "EXCEPTION",
                OrderNumber: orderNumber,
                PayProId: null,
                ConnectPayId: null,
                Click2PayUrl: null,
                BillUrl: null,
                OrderAmount: amount,
                Description: "Unable to communicate with PayPro payment gateway."
            );
        }
    }

    /// <inheritdoc />
    public async Task<PayProOrderStatusResult> QueryOrderStatusAsync(
        string orderNumber,
        string? payProId = null,
        CancellationToken cancellationToken = default)
    {
        var opts = CurrentOptions;
        var baseUrl = opts.GetNormalizedBaseUrl();

        // 1. First attempt: Query by Order_Id using POST /v2/ppro/ggosboi
        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            try
            {
                var ggosboiUrl = $"{baseUrl}/v2/ppro/ggosboi";
                var payload = new
                {
                    userName = opts.Username,
                    Order_Id = orderNumber
                };

                using var response = await SendWithAuthRetryAsync(token =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Post, ggosboiUrl)
                    {
                        Content = JsonContent.Create(payload, options: ExactCaseJsonOptions)
                    };
                    if (!string.IsNullOrWhiteSpace(token)) req.Headers.Add("Token", token);
                    return req;
                }, cancellationToken);

                if (response is { IsSuccessStatusCode: true })
                {
                    var contentString = await response.Content.ReadAsStringAsync(cancellationToken);
                    var parsed = ParseOrderStatusResponse(contentString, orderNumber, payProId, "Status retrieved via ggosboi");
                    if (parsed != null) return parsed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("PayPro ggosboi status query failed for {OrderNumber}: {Message}. Attempting ggos fallback.", orderNumber, ex.Message);
            }
        }

        // 2. Fallback: Query by cpayId using POST /v2/ppro/ggos if payProId is present
        if (!string.IsNullOrWhiteSpace(payProId))
        {
            try
            {
                var ggosUrl = $"{baseUrl}/v2/ppro/ggos";
                var ggosPayload = new
                {
                    userName = opts.Username,
                    cpayId = payProId
                };

                using var response = await SendWithAuthRetryAsync(token =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Post, ggosUrl)
                    {
                        Content = JsonContent.Create(ggosPayload, options: ExactCaseJsonOptions)
                    };
                    if (!string.IsNullOrWhiteSpace(token)) req.Headers.Add("Token", token);
                    return req;
                }, cancellationToken);

                if (response is { IsSuccessStatusCode: true })
                {
                    var contentString = await response.Content.ReadAsStringAsync(cancellationToken);
                    var parsed = ParseOrderStatusResponse(contentString, orderNumber, payProId, "Status retrieved via ggos");
                    if (parsed != null) return parsed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("PayPro ggos status query failed for {OrderNumber}: {Message}", orderNumber, ex.Message);
            }
        }

        return new PayProOrderStatusResult(
            IsSuccess: false,
            Status: "UNKNOWN",
            AmountPaid: 0,
            AmountPayable: 0,
            OrderNumber: orderNumber,
            PayProId: payProId,
            DatePaid: null,
            Description: "Unable to determine order status from PayPro V2"
        );
    }

    private static PayProOrderStatusResult? ParseOrderStatusResponse(
        string contentString,
        string orderNumber,
        string? payProId,
        string description)
    {
        using var doc = JsonDocument.Parse(contentString);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() <= 1)
            return null;

        var first = doc.RootElement[0];
        var status = first.TryGetProperty("Status", out var sProp) ? sProp.GetString() ?? "" : "";
        if (status != "00") return null;

        var second = doc.RootElement[1];
        var orderStatus = second.TryGetProperty("OrderStatus", out var os) ? os.GetString() ?? "" : "";
        var amtPaid = TryGetDecimalFlexible(second, "OrderAmountPaid");
        var amtPayable = TryGetDecimalFlexible(second, "AmountPayable");
        var datePaidStr = second.TryGetProperty("DatePaid", out var dp) ? dp.GetString() : null;
        DateTimeOffset? datePaid = TryParsePayProDate(datePaidStr);

        return new PayProOrderStatusResult(
            IsSuccess: true,
            Status: orderStatus.ToUpperInvariant(),
            AmountPaid: amtPaid,
            AmountPayable: amtPayable,
            OrderNumber: orderNumber,
            PayProId: payProId,
            DatePaid: datePaid,
            Description: description
        );
    }

    private static decimal TryGetDecimalFlexible(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
            return 0m;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var numVal))
            return numVal;

        if (prop.ValueKind == JsonValueKind.String)
        {
            var raw = prop.GetString()?.Replace(",", "").Trim();
            if (decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var strVal))
                return strVal;
        }

        return 0m;
    }

    private static DateTimeOffset? TryParsePayProDate(string? dateStr)
    {
        if (string.IsNullOrWhiteSpace(dateStr))
            return null;

        string[] formats =
        [
            "dd/MM/yyyy",
            "dd/MM/yyyy HH:mm:ss",
            "MM/dd/yyyy",
            "MM/dd/yyyy HH:mm:ss",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-ddTHH:mm:ssZ"
        ];

        if (DateTimeOffset.TryParseExact(dateStr.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var exact))
            return exact;

        return DateTimeOffset.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _optionsChangeListener?.Dispose();
            _authSemaphore.Dispose();
            _disposed = true;
        }
        GC.SuppressFinalize(this);
    }
}
