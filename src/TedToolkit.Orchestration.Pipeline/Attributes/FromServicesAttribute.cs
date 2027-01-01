namespace TedToolkit.Orchestration.Pipeline.Attributes;

/// <summary>Resolves a Step function parameter from the caller-owned DI scope.</summary>
/// <param name="key">The service key, or <see langword="null"/> to resolve an ordinary service.</param>
/// <remarks>The executor resolves the service before the retry loop. The caller keeps the scope alive through completion. An empty string is a valid key.</remarks>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class FromServicesAttribute(string? key = null) : Attribute
{
    /// <summary>Gets the service key, or <see langword="null"/> for an ordinary service.</summary>
    public string? Key { get; } = key;
}
