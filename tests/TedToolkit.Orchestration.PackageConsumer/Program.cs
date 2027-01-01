using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TedToolkit.Orchestration.Pipeline;
using TedToolkit.Orchestration.Pipeline.Attributes;
using TedToolkit.Orchestration.StateMachine;

public static class Program
{
    public static async Task Main()
    {
        using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<IOffset, Offset>()
            .BuildServiceProvider();

        var result = new Root.ConfigurationPipeline(services).Execute(40);
        var route = OrderMachine.Transitions.Single();
        if (route.Source != OrderState.Draft || route.Destination != OrderState.Completed ||
            route.Trigger != nameof(OrderMachine.CompleteAsync))
            throw new InvalidOperationException("Package consumer received unexpected transition metadata.");

        OrderGraph.EnsureTransition(OrderState.Draft, OrderState.Completed);
        var typed = new TypedOrder(OrderState.Draft);
        if (!TypedOrder.TryGetDestination(typed.State, OrderCommand.Complete, out var target) ||
            target != OrderState.Completed || TypedOrder.GetDestination(typed.State, OrderCommand.Complete) != target ||
            TypedOrder.Transitions.Single().Trigger != OrderCommand.Complete)
            throw new InvalidOperationException("Typed route lookup failed.");
        if (OrderCommands.GetDestination(typed.State, OrderCommand.Complete) != target ||
            OrderCommands.Transitions.Single() != TypedOrder.Transitions.Single())
            throw new InvalidOperationException("Static and executable command routes disagree.");
        typed.Fire(OrderCommand.Complete);
        if (typed.State != target || typed.CanFire(OrderCommand.Complete))
            throw new InvalidOperationException("Synchronous enum dispatch failed.");

        var approval = new Approval(OrderState.Draft);
        if (!approval.TryDecide(Decision.Defer).Succeeded || approval.State != OrderState.Draft ||
            !approval.TryDecide(Decision.Accept).Succeeded ||
            approval.State != target || Approval.Transitions[0].When is not Decision.Accept)
            throw new InvalidOperationException("Conditional trigger dispatch failed.");

        var machine = new OrderMachine();
        await machine.CompleteAsync();
        if (result.Inner.Adjusted != 42 || machine.State != OrderState.Completed)
            throw new InvalidOperationException("Package consumer produced an unexpected result.");

        Console.WriteLine($"{result.Inner.Adjusted}:{machine.State}");
    }
}

public interface IOffset
{
    int Value { get; }
}

public sealed class Offset : IOffset
{
    public int Value => 2;
}

internal static class PackageSteps
{
    [Step]
    internal static int AddOffset(
        int value,
        [FromServices] IOffset offset,
        [FromServices] ILogger logger,
        CancellationToken token)
    {
        logger.LogDebug("Executing package leaf");
        return value + offset.Value;
    }
}

public static partial class Inner
{
    [Pipeline]
    public static void Configure(StepGraph steps, int value)
    {
        var adjusted = steps.AddOffset(value).WithDisplayName("Package leaf");
    }
}

public static partial class Root
{
    [Pipeline]
    public static void Configuration(StepGraph steps, int value)
    {
        var inner = steps.Configure(value);
    }
}

public enum OrderState
{
    Draft,
    Completed,
}

[StateMachine<OrderState>(OrderState.Draft, GenerateTransitionMetadata = true)]
public sealed partial class OrderMachine
{
    [TransitionTo(OrderState.Completed, OrderState.Draft)]
    public partial ValueTask CompleteAsync();
}

public enum OrderCommand { Complete }

[TransitionGraph<OrderState>]
[TransitionFrom(OrderState.Draft, OrderState.Completed)]
public static partial class OrderGraph;

[TransitionGraph<OrderState, OrderCommand>(GenerateTransitionMetadata = true)]
[TransitionOn(OrderCommand.Complete, OrderState.Completed, OrderState.Draft)]
public static partial class OrderCommands;

[StateMachine<OrderState, OrderCommand>(GenerateTransitionValidation = true, GenerateTransitionMetadata = true)]
public sealed partial class TypedOrder
{
    [TransitionTo(OrderState.Completed, OrderState.Draft)]
    public partial void Complete();
}

public enum Decision { Accept, Defer }

[StateMachine<OrderState>(GenerateTransitionMetadata = true)]
public sealed partial class Approval
{
    [TransitionWhen(OrderState.Completed, OrderState.Draft, Decision.Accept)]
    [TransitionOtherwiseTo(OrderState.Draft, OrderState.Draft)]
    public partial void Decide(Decision decision);
}
