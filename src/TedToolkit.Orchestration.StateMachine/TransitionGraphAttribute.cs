namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Generates static transition validation on a static partial class with TransitionTo or TransitionFrom attributes.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TransitionGraphAttribute<TState> : Attribute where TState : struct, Enum
{
    /// <summary>Also generate the read-only list of declared source and destination pairs.</summary>
    public bool GenerateTransitionMetadata { get; set; }
}

/// <summary>Generates static pair validation and command lookup for class-level TransitionOn routes.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <typeparam name="TTrigger">The command enum.</typeparam>
/// <remarks>
/// Each source and command selects at most one destination. Check a specific command with
/// <c>TryGetDestination</c> or <c>GetDestination</c>. A pair check accepts an edge allowed by any command.
/// The generated graph has no instance state or lifecycle callbacks.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TransitionGraphAttribute<TState, TTrigger> : Attribute
    where TState : struct, Enum
    where TTrigger : struct, Enum
{
    /// <summary>Also expose the declared routes as read-only typed transition metadata.</summary>
    public bool GenerateTransitionMetadata { get; set; }
}
