namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Declares one source and its direct destinations on a static graph without commands.</summary>
/// <remarks>Each destination creates a separate edge. Repeating an edge through TransitionTo is a compile-time error.</remarks>
/// <param name="sourceState">The permitted source.</param>
/// <param name="targetStates">One or more named destinations.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class TransitionFromAttribute(object sourceState, params object[] targetStates) : Attribute
{
    /// <summary>Gets the source.</summary>
    public object SourceState { get; } = sourceState;

    /// <summary>Gets the destinations in declaration order.</summary>
    public IReadOnlyList<object> TargetStates { get; } = targetStates;
}
