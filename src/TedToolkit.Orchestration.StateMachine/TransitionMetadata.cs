namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Describes one declared route without evaluating its guard or executing a trigger.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <param name="Source">The state from which this route is considered.</param>
/// <param name="Trigger">The declared trigger method name, including any Async suffix.</param>
/// <param name="Destination">The state entered when this route is selected.</param>
/// <param name="Guard">The resolved guard method name, or null for unconditional and fallback routes.</param>
/// <param name="IsFallback">Whether this route applies when no guarded candidate matches.</param>
public readonly record struct TransitionMetadata<TState>(
    TState Source, string Trigger, TState Destination, string? Guard, bool IsFallback)
    where TState : struct, Enum;
