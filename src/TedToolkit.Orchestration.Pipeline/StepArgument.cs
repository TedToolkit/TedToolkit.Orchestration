namespace TedToolkit.Orchestration.Pipeline;

/// <summary>A compile-time argument: an expression, dependency, or omitted execution input.</summary>
/// <typeparam name="TValue">The step parameter type.</typeparam>
public readonly struct StepArgument<TValue>
{
    /// <summary>Binds an input expression that the generated executor evaluates before the retry loop.</summary>
    /// <param name="value">The expression whose source is mirrored.</param>
    public static implicit operator StepArgument<TValue>(TValue value) => default;

    /// <summary>Passes the upstream result to this parameter once the producing step succeeds.</summary>
    /// <param name="source">The upstream step marker.</param>
    public static implicit operator StepArgument<TValue>(StepBuilder<TValue> source) => default;
}
