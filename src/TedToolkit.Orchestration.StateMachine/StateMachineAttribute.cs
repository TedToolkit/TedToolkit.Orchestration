namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Declares a partial class whose state machine base and triggers are generated at compilation.</summary>
/// <typeparam name="TState">The enum used as the machine state.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class StateMachineAttribute<TState> : Attribute
    where TState : struct, Enum
{
    /// <summary>Gets or sets whether to generate a static read-only Transitions list on the machine.</summary>
    public bool GenerateTransitionMetadata { get; set; }

    /// <summary>Generate static CanTransition and EnsureTransition for unconditional routes without lifecycle handlers.</summary>
    public bool GenerateTransitionValidation { get; set; }

    /// <summary>Generate destination-based dispatch for triggers with an optional shared context.</summary>
    public bool GenerateMoveTo { get; set; }

    /// <summary>Initializes the attribute without declaring a default initial state.</summary>
    public StateMachineAttribute()
    {
    }

    /// <summary>Initializes the attribute with the state used by the generated parameterless constructor.</summary>
    /// <param name="initialState">The default initial state.</param>
    public StateMachineAttribute(TState initialState)
    {
    }
}

/// <summary>Binds parameterless triggers to members of an enum by name, ignoring a final Async suffix.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
/// <typeparam name="TTrigger">The command enum. Multiple machines may share a subset of its members.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class StateMachineAttribute<TState, TTrigger> : Attribute
    where TState : struct, Enum
    where TTrigger : struct, Enum
{
    /// <summary>Generate a read-only list of routes with typed trigger values.</summary>
    public bool GenerateTransitionMetadata { get; set; }

    /// <summary>Generate CanTransition, EnsureTransition, GetDestination and TryGetDestination for unconditional routes without handlers.</summary>
    public bool GenerateTransitionValidation { get; set; }

    /// <summary>Generate destination-based dispatch for the parameterless commands.</summary>
    public bool GenerateMoveTo { get; set; }

    /// <summary>Require an explicit initial state when constructing the machine.</summary>
    public StateMachineAttribute() { }

    /// <summary>Also generate a parameterless constructor.</summary>
    /// <param name="initialState">The initial state used by the generated parameterless constructor.</param>
    public StateMachineAttribute(TState initialState) { }
}
