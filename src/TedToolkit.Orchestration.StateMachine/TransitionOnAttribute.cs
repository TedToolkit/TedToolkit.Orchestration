namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Declares a command and its destination for one or more sources on a typed static graph.</summary>
/// <remarks>Use separate declarations when the same command selects different targets from different sources.</remarks>
/// <param name="trigger">A named command.</param>
/// <param name="targetState">The destination selected by the command.</param>
/// <param name="sourceStates">One or more permitted sources.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class TransitionOnAttribute(object trigger, object targetState, params object[] sourceStates) : Attribute
{
    /// <summary>Gets the command.</summary>
    public object Trigger { get; } = trigger;

    /// <summary>Gets the destination.</summary>
    public object TargetState { get; } = targetState;

    /// <summary>Gets the permitted sources in declaration order.</summary>
    public IReadOnlyList<object> SourceStates { get; } = sourceStates;
}
