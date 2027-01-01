namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Generates static transition validation on a static partial class with class-level TransitionTo attributes.</summary>
/// <typeparam name="TState">The state enum.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TransitionGraphAttribute<TState> : Attribute where TState : struct, Enum
{
    /// <summary>Also generate the read-only list of declared source and destination pairs.</summary>
    public bool GenerateTransitionMetadata { get; set; }
}
