namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Declares one source and its direct destinations on a static graph without commands.</summary>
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
