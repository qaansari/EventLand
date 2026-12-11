namespace EventLand.Application.Common.Models;

/// <summary>
/// Strongly-typed configuration options for PayPro Pakistan payment gateway.
/// Injected via IOptions<PayProOptions> or IOptionsSnapshot<PayProOptions>.
/// Sensitive properties (Password, ClientSecret) MUST NEVER be committed to source control.
/// </summary>
public class PayProOptions
{
    public const string SectionName = "PayPro";

    /// <summary>
    /// Environment: "Demo" (Sandbox) or "Production" (Live). Defaults to "Demo".
    /// </summary>
    public string Environment { get; set; } = "Demo";

    /// <summary>
    /// PayPro V2 API Base URL (Default: "http://demoapi.paypro.com.pk/").
    /// </summary>
    public string BaseUrl { get; set; } = "http://demoapi.paypro.com.pk/";

    /// <summary>
    /// Backward-compatibility alias for BaseUrl.
    /// </summary>
    public string ApiUrl
    {
        get => BaseUrl;
        set => BaseUrl = value;
    }

    /// <summary>
    /// PayPro Merchant Username (Secret - supplied via User Secrets or PayPro__Username env var).
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// PayPro Merchant Password (Secret - supplied via User Secrets or PayPro__Password env var).
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// PayPro Client ID (Secret - supplied via User Secrets or PayPro__ClientId env var).
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// PayPro Client Secret (Secret - supplied via User Secrets or PayPro__ClientSecret env var).
    /// </summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Return URL where customers are redirected after completing Click2Pay card payment.
    /// </summary>
    public string ReturnUrl { get; set; } = string.Empty;

    /// <summary>
    /// Normalized BaseUrl without trailing slash.
    /// </summary>
    public string GetNormalizedBaseUrl() => (BaseUrl ?? string.Empty).Trim().TrimEnd('/');

    /// <summary>
    /// Indicates whether the gateway is configured in Live / Production mode.
    /// </summary>
    public bool IsProduction =>
        string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment, "Live", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indicates whether the gateway is configured in Demo / Sandbox mode.
    /// Never treats an explicit Production/Live configuration as Demo.
    /// </summary>
    public bool IsDemo =>
        !IsProduction &&
        (string.Equals(Environment, "Demo", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Environment, "Test", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Environment, "Development", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Backward compatibility alias for IsDemo.
    /// </summary>
    public bool IsTest => IsDemo;

    /// <summary>
    /// Validates configuration without revealing any sensitive values in messages.
    /// Returns a list of missing configuration key names.
    /// </summary>
    public (bool IsValid, IReadOnlyList<string> MissingKeys) Validate()
    {
        var missing = new List<string>();

        if (string.IsNullOrWhiteSpace(BaseUrl)) missing.Add("PayPro:BaseUrl");
        if (string.IsNullOrWhiteSpace(Username)) missing.Add("PayPro:Username");
        if (string.IsNullOrWhiteSpace(ClientId)) missing.Add("PayPro:ClientId");
        if (string.IsNullOrWhiteSpace(ClientSecret)) missing.Add("PayPro:ClientSecret");

        return (missing.Count == 0, missing);
    }

    /// <summary>
    /// Validates full live gateway configuration including webhook Password and HTTPS requirement.
    /// Returns missing or invalid configuration key names without exposing secrets.
    /// </summary>
    public (bool IsValid, IReadOnlyList<string> Issues) ValidateForLive()
    {
        var issues = new List<string>(Validate().MissingKeys);

        if (string.IsNullOrWhiteSpace(Password))
            issues.Add("PayPro:Password");

        var normalizedBase = GetNormalizedBaseUrl();
        if (!string.IsNullOrWhiteSpace(normalizedBase))
        {
            if (!Uri.TryCreate(normalizedBase, UriKind.Absolute, out var uri))
            {
                issues.Add("PayPro:BaseUrl (invalid URI)");
            }
            else if (IsProduction)
            {
                if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    issues.Add("PayPro:BaseUrl (HTTPS required in Production)");

                if (uri.Host.Contains("demoapi", StringComparison.OrdinalIgnoreCase))
                    issues.Add("PayPro:BaseUrl (demo host not permitted in Production)");
            }
        }

        return (issues.Count == 0, issues);
    }

    public override string ToString()
    {
        var maskedClient = string.IsNullOrEmpty(ClientId) ? "[EMPTY]" : "[REDACTED]";
        var maskedUser = string.IsNullOrEmpty(Username) ? "[EMPTY]" : "[REDACTED]";
        var maskedSecret = string.IsNullOrEmpty(ClientSecret) ? "[EMPTY]" : "[REDACTED]";
        var maskedPass = string.IsNullOrEmpty(Password) ? "[EMPTY]" : "[REDACTED]";
        return $"[PayProOptions: Environment={Environment}, BaseUrl={GetNormalizedBaseUrl()}, ClientId={maskedClient}, Username={maskedUser}, ClientSecret={maskedSecret}, Password={maskedPass}]";
    }
}

/// <summary>
/// Wraps a static IOptions instance as an IOptionsMonitor for unit test construction.
/// </summary>
public sealed class StaticPayProOptionsMonitor : Microsoft.Extensions.Options.IOptionsMonitor<PayProOptions>
{
    public StaticPayProOptionsMonitor(PayProOptions currentValue) => CurrentValue = currentValue;
    public PayProOptions CurrentValue { get; }
    public PayProOptions Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<PayProOptions, string?> listener) => null;
}
