namespace TedToolkit.Orchestration.StateMachine;

/// <summary>Holds the current state and publishes transitions for a generated machine.</summary>
/// <remarks>
/// Construction sets the initial state silently. Serialize access when sharing an instance.
/// Guards, lifecycle handlers and event subscribers may query availability, but triggering
/// another transition on the same instance from a callback throws <see cref="ReentrantTriggerException"/>.
/// </remarks>
/// <typeparam name="TState">The state enum.</typeparam>
public class StateMachine<TState>
    where TState : struct, Enum
{
    private TState _state;
    private int _stateMachineCallbackDepth;

    /// <summary>Creates a state machine in the supplied state.</summary>
    /// <param name="initialState">The state exposed before the first transition.</param>
    public StateMachine(TState initialState)
    {
        _state = initialState;
    }

    /// <summary>Gets the current state.</summary>
    public TState State
    {
        get => _state;
        protected set => _state = value;
    }

    /// <summary>Occurs after the state changes and before entry. If a subscriber throws, the new state remains active and entry is skipped.</summary>
    public event StateTransitionEventHandler<TState>? Transitioned;

    /// <summary>Occurs after all entry handlers succeed. Rejected triggers and capability checks raise neither transition event.</summary>
    public event StateTransitionEventHandler<TState>? TransitionCompleted;

    /// <summary>Publishes a committed transition before entry handlers run.</summary>
    /// <param name="source">The state that was exited.</param>
    /// <param name="destination">The committed state.</param>
    protected void RaiseTransitioned(TState source, TState destination)
    {
        var handler = Transitioned;
        if (handler is null) return;
        using (EnterConsumerCallback())
        {
            handler(this, new StateTransition<TState>(source, destination));
        }
    }

    /// <summary>Publishes a transition after all entry handlers complete.</summary>
    /// <param name="source">The state that was exited.</param>
    /// <param name="destination">The committed state.</param>
    protected void RaiseTransitionCompleted(TState source, TState destination)
    {
        var handler = TransitionCompleted;
        if (handler is null) return;
        using (EnterConsumerCallback())
        {
            handler(this, new StateTransition<TState>(source, destination));
        }
    }

    /// <summary>Gets whether generated code is currently invoking consumer behavior.</summary>
    protected bool IsConsumerCallbackActive => _stateMachineCallbackDepth != 0;

    /// <summary>Enters generated invocation of consumer behavior.</summary>
    protected ConsumerCallbackScope EnterConsumerCallback()
    {
        _stateMachineCallbackDepth++;
        return new ConsumerCallbackScope(this);
    }

    /// <summary>Restores the callback depth when a generated consumer invocation ends.</summary>
    protected readonly struct ConsumerCallbackScope : IDisposable
    {
        private readonly StateMachine<TState> _machine;

        internal ConsumerCallbackScope(StateMachine<TState> machine)
        {
            _machine = machine;
        }

        /// <inheritdoc />
        public void Dispose() => _machine._stateMachineCallbackDepth--;
    }
}
