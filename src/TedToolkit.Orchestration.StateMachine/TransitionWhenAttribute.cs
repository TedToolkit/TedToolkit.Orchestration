namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Routes a trigger from one source when its enum argument equals a named member.</summary>
/// <remarks>An unmatched value follows TransitionOtherwiseTo if present. Otherwise the trigger reports GuardRejected.</remarks>
/// <param name="targetState">The selected destination.</param>
/// <param name="sourceState">The permitted source.</param>
/// <param name="value">A named constant of the trigger parameter's enum type.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class TransitionWhenAttribute(object targetState, object sourceState, object value) : Attribute
{
    /// <summary>Gets the destination.</summary>
    public object TargetState { get; } = targetState;

    /// <summary>Gets the source.</summary>
    public object SourceState { get; } = sourceState;

    /// <summary>Gets the argument value that selects this destination.</summary>
    public object Value { get; } = value;
}
