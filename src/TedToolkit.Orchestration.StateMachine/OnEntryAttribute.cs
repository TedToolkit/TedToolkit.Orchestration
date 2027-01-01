namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Runs after the destination is committed and before any trigger-specific entry handler. Failure leaves the destination active.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class OnEntryAttribute : Attribute
{
    /// <summary>Creates an entry lifecycle declaration.</summary>
    /// <param name="states">The states whose entry invokes the attributed method.</param>
    public OnEntryAttribute(params object[] states)
    {
        States = states;
    }

    /// <summary>Gets the states whose entry invokes the attributed method.</summary>
    public IReadOnlyList<object> States { get; }
}