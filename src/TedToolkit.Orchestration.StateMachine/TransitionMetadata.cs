namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Describes one declared route without evaluating its guard or executing a trigger.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <param name="Source">The state from which this route is considered.</param>
/// <param name="Trigger">The declared trigger method name, including any Async suffix.</param>
/// <param name="Destination">The state entered when this route is selected.</param>
/// <param name="Guard">The resolved guard method name, or null when the route uses no guard method.</param>
/// <param name="IsFallback">Whether this route applies when no guarded candidate matches.</param>
public readonly record struct TransitionMetadata<TState>(
    TState Source, string Trigger, TState Destination, string? Guard, bool IsFallback)
    where TState : struct, Enum
{
    /// <summary>Gets the enum case of a TransitionWhen route, or null for other routes.</summary>
    public Enum? When { get; init; }
}

/// <summary>Describes one declared route without evaluating its guard or executing a trigger.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <typeparam name="TTrigger">The trigger enum.</typeparam>
/// <param name="Source">The state from which this route is considered.</param>
/// <param name="Trigger">The enum member bound to the trigger.</param>
/// <param name="Destination">The state entered when this route is selected.</param>
/// <param name="Guard">The resolved guard method name, or null when the route uses no guard method.</param>
/// <param name="IsFallback">Whether this route applies when no guarded candidate matches.</param>
public readonly record struct TransitionMetadata<TState, TTrigger>(
    TState Source, TTrigger Trigger, TState Destination, string? Guard, bool IsFallback)
    where TState : struct, Enum
    where TTrigger : struct, Enum;

/// <summary>One allowed pair in a static transition graph.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <param name="Source">The permitted starting state.</param>
/// <param name="Destination">The permitted next state.</param>
public readonly record struct TransitionEdge<TState>(TState Source, TState Destination)
    where TState : struct, Enum;
