namespace EventLand.UnitTests;

using System;
using Microsoft.Extensions.Options;

/// <summary>
/// Wraps a static options value as an <see cref="IOptionsMonitor{TOptions}"/> for unit test construction.
/// </summary>
public sealed class StaticOptionsMonitor<TOptions>(TOptions currentValue) : IOptionsMonitor<TOptions>
{
    public TOptions CurrentValue { get; } = currentValue;

    public TOptions Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
}

public static class StaticOptionsMonitor
{
    public static IOptionsMonitor<TOptions> Create<TOptions>(TOptions currentValue) =>
        new StaticOptionsMonitor<TOptions>(currentValue);
}

