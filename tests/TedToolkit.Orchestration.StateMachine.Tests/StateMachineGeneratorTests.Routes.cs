namespace TedToolkit.Orchestration.StateMachine.Tests;

public partial class StateMachineGeneratorTests
{
    [Test]
    public async Task StaticCommandsSharePairChecksAndEmitNoInstanceDispatch()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { Draft = -2, Queued = 7, Done = 99 }
            public enum Command { @new = 3, Retry = 8, Other = 42 }

            [TransitionGraph<Phase, Command>(GenerateTransitionMetadata = true)]
            [TransitionOn(Command.@new, Phase.Queued, Phase.Draft, Phase.Done)]
            [TransitionOn(Command.@new, Phase.Done, Phase.Queued)]
            [TransitionOn(Command.Retry, Phase.Queued, Phase.Done)]
            public static partial class Graph;

            public static class Scenario
            {
                public static bool Run()
                {
                    if (Graph.Transitions.Count != 4 || Graph.Transitions[1].Source != Phase.Done
                        || Graph.Transitions[2].Destination != Phase.Done) return false;
                    foreach (var route in Graph.Transitions)
                    {
                        Graph.EnsureTransition(route.Source, route.Destination);
                        if (Graph.GetDestination(route.Source, route.Trigger) != route.Destination ||
                            route.Guard != null || route.IsFallback) return false;
                    }
                    if (Graph.TryGetDestination(Phase.Draft, Command.Retry, out var target) || target != default ||
                        Graph.TryGetDestination((Phase)42, Command.@new, out _) ||
                        Graph.TryGetDestination(Phase.Done, (Command)99, out _) ||
                        Graph.CanTransition(Phase.Draft, Phase.Done)) return false;
                    try { Graph.GetDestination(Phase.Queued, Command.Other); return false; }
                    catch (TriggerRejectedException ex) when (ex.State is Phase.Queued && ex.Trigger == "Other"
                        && ex.Rejection == TriggerRejection.NotPermitted) { }
                    var type = typeof(Graph);
                    return type.IsAbstract && type.IsSealed && type.GetConstructors().Length == 0
                        && type.GetEvents().Length == 0 && type.GetProperty("State") is null
                        && type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
                            | System.Reflection.BindingFlags.DeclaredOnly).Length == 5;
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task GraphsExpandDestinationsInOrderAndOnlyReserveEmittedNames()
    {
        var run = await Compile<Func<bool>>("""
            public enum P { A, B, C }
            [TransitionGraph<P>(GenerateTransitionMetadata = true)]
            [TransitionFrom(P.A, P.B, P.C)]
            [TransitionTo(P.A, P.C)]
            public static partial class Pairs;

            [TransitionGraph<P, P>]
            [TransitionOn(P.B, P.C, P.A)]
            public static partial class Commands { public static void Fire() {} }

            public static class Scenario
            {
                public static bool Run() =>
                    Pairs.Transitions.Count == 3 && Pairs.Transitions[0] == new TransitionEdge<P>(P.A, P.B)
                    && Pairs.Transitions[1] == new TransitionEdge<P>(P.A, P.C)
                    && Pairs.CanTransition(P.C, P.A) && !Pairs.CanTransition(P.B, P.A)
                    && !Pairs.CanTransition(P.A, P.A) && Pairs.CanTransition(P.A, P.C)
                    && Commands.GetDestination(P.A, P.B) == P.C
                    && typeof(Commands).GetProperty("Transitions") is null;
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task GraphGeneratesOnlyStaticValidationAndOptionalEdges()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { Draft = -2, Queued = 7, Done = 99 }

            [TransitionGraph<Phase>(GenerateTransitionMetadata = true)]
            [TransitionTo(Phase.Queued, Phase.Draft, Phase.Queued)]
            [TransitionTo(Phase.Done, Phase.Queued)]
            public static partial class Graph;

            public static class Scenario
            {
                public static bool Run()
                {
                    Graph.EnsureTransition(Phase.Draft, Phase.Queued);
                    try { Graph.EnsureTransition(Phase.Done, Phase.Queued); return false; }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("Done") && ex.Message.Contains("Queued")) { }
                    return Graph.CanTransition(Phase.Queued, Phase.Queued)
                        && !Graph.CanTransition(Phase.Done, Phase.Done)
                        && !Graph.CanTransition((Phase)42, Phase.Queued)
                        && !Graph.CanTransition(Phase.Draft, (Phase)42)
                        && Graph.Transitions.Count == 3
                        && typeof(Graph).GetConstructors().Length == 0
                        && typeof(Graph).GetMethod("TryQueuedAsync") is null;
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task TypedTriggersShareOneGraphWithStaticQueriesAndMetadata()
    {
        var run = await Compile<Func<Task<bool>>>("""
            public enum Phase { Draft, Queued, Done }
            public enum Command { Start, Complete, Unused }

            [StateMachine<Phase, Command>(Phase.Draft, GenerateTransitionValidation = true, GenerateTransitionMetadata = true)]
            public sealed partial class Flow
            {
                [TransitionTo(Phase.Queued, Phase.Draft)]
                public partial ValueTask StartAsync();

                [TransitionTo(Phase.Done, Phase.Queued)]
                public partial void Complete();
            }
            public static class Scenario
            {
                public static async Task<bool> Run()
                {
                    var flow = new Flow();
                    var changes = 0;
                    flow.Transitioned += (_, _) => changes++;
                    if (!Flow.TryGetDestination(Phase.Draft, Command.Start, out var next) || next != Phase.Queued
                        || Flow.TryGetDestination(Phase.Queued, Command.Start, out _)
                        || Flow.TryGetDestination(Phase.Draft, Command.Unused, out _)
                        || !Flow.CanTransition(Phase.Draft, Phase.Queued)
                        || !await flow.CanFireAsync(Command.Start) || changes != 0) return false;
                    TransitionMetadata<Phase, Command> first = Flow.Transitions[0];
                    if (first.Trigger != Command.Start || first.Source != Phase.Draft) return false;
                    await flow.FireAsync(Command.Start);
                    if (!(await flow.TryFireAsync(Command.Complete)).Succeeded || changes != 2) return false;
                    if ((await flow.TryFireAsync(Command.Unused)).Rejection != TriggerRejection.NotPermitted
                        || await flow.CanFireAsync((Command)123)) return false;
                    try { await flow.FireAsync(Command.Start); return false; }
                    catch (TriggerRejectedException) { return flow.State == Phase.Done; }
                }
            }
            """);
        await Assert.That(await run()).IsTrue();
    }

    [Test]
    public async Task SynchronousTriggersKeepGuardsCallbacksAndReentryProtection()
    {
        var run = await Compile<Func<string>>("""
            public enum Phase { Draft, Done }

            [StateMachine<Phase>]
            public sealed partial class Flow
            {
                public string Log = "";
                [TransitionTo(Phase.Done, Phase.Draft, Guard = nameof(CanSubmitGuard))]
                public partial void Submit(bool allowed);
                private bool CanSubmitGuard(bool allowed) => allowed;
                [OnExit(Phase.Draft)]
                private void Exit() => Log += "exit ";
                [OnEntry(Phase.Done)]
                private void Enter() => Log += "enter ";
                [OnEntryFrom(Phase.Done, nameof(Submit))]
                private void From() => Log += "from ";
            }
            public static class Scenario
            {
                public static string Run()
                {
                    var flow = new Flow(Phase.Draft);
                    flow.Transitioned += (_, _) =>
                    {
                        try { flow.Submit(true); }
                        catch (ReentrantTriggerException) { flow.Log += "event "; }
                    };
                    flow.TransitionCompleted += (_, _) => flow.Log += "complete";
                    if (flow.CanSubmit(false) || flow.TrySubmit(false).Rejection != TriggerRejection.GuardRejected) return "bad";
                    flow.Submit(true);
                    try { flow.Submit(true); return "bad"; }
                    catch (TriggerRejectedException) { return flow.Log; }
                }
            }
            """);
        await Assert.That(run()).IsEqualTo("exit event enter from complete");
    }

    [Test]
    public async Task SynchronousCommandsSupportPartialEnumsAndStateDependentTargets()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { Off, On }
            public enum Key { Toggle, Other }

            [StateMachine<Phase, Key>(GenerateTransitionValidation = true)]
            public sealed partial class Switch
            {
                [TransitionTo(Phase.On, Phase.Off)]
                [TransitionTo(Phase.Off, Phase.On)]
                public partial void Toggle();
            }
            public static class Scenario
            {
                public static bool Run()
                {
                    var item = new Switch(Phase.Off);
                    if (!item.CanFire(Key.Toggle) || item.CanFire(Key.Other)) return false;
                    item.Fire(Key.Toggle);
                    if (!Switch.TryGetDestination(item.State, Key.Toggle, out var next) || next != Phase.Off) return false;
                    if (!item.TryFire(Key.Toggle).Succeeded || item.State != Phase.Off) return false;
                    try { item.Fire(Key.Other); return false; }
                    catch (TriggerRejectedException ex)
                    {
                        return ex.Rejection == TriggerRejection.NotPermitted && typeof(Switch).GetProperty("Transitions") is null;
                    }
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task TypedDispatchExecutesGuardedAsyncRoutesWithoutEvaluatingGuardsForMetadata()
    {
        var run = await Compile<Func<Task<bool>>>("""
            public enum Phase { Initial, Accepted, Deferred }
            public enum Command { Submit }

            [StateMachine<Phase, Command>(GenerateTransitionMetadata = true)]
            public sealed partial class Flow
            {
                public int Calls;
                [TransitionTo(Phase.Accepted, Phase.Initial)]
                [TransitionOtherwiseTo(Phase.Deferred, Phase.Initial)]
                public partial ValueTask SubmitAsync();
                private Task<bool> CanSubmit() => Task.FromResult(++Calls > 2);
            }
            public static class Scenario
            {
                public static async Task<bool> Run()
                {
                    var flow = new Flow(Phase.Initial);
                    var routes = Flow.Transitions;
                    if (flow.Calls != 0 || routes[0].Guard != "CanSubmit" || !routes[1].IsFallback) return false;
                    if (!await flow.CanFireAsync(Command.Submit) || flow.Calls != 1) return false;
                    await flow.FireAsync(Command.Submit);
                    return flow.State == Phase.Deferred && flow.Calls == 2
                        && typeof(Flow).GetMethod("TryGetDestination") is null;
                }
            }
            """);
        await Assert.That(await run()).IsTrue();
    }

    [Test]
    public async Task StaticChecksDoNotNeedMetadataOrRequireDestinationUniquenessAcrossTriggers()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { New, Done }
            [StateMachine<Phase>(GenerateTransitionValidation = true)]
            public sealed partial class Flow
            {
                [TransitionTo(Phase.Done, Phase.New)]
                public partial void Finish();
                [TransitionTo(Phase.Done, Phase.New)]
                public partial ValueTask SkipAsync(int __target, int __matches);
            }
            [TransitionGraph<Phase>]
            [TransitionTo(Phase.Done, Phase.New)]
            internal static partial class Graph;
            public static class Scenario
            {
                public static bool Run() => Graph.CanTransition(Phase.New, Phase.Done)
                    && Flow.CanTransition(Phase.New, Phase.Done)
                    && !Flow.CanTransition(Phase.Done, Phase.New)
                    && typeof(Flow).GetProperty("Transitions") is null && typeof(Graph).GetProperty("Transitions") is null;
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task ProtectsStateAssignmentOnTypedMachines()
    {
        var diagnostics = await AnalyzeAsync("""
            public enum Phase { Draft, Done }
            public enum Command { Submit }
            [StateMachine<Phase, Command>]
            public sealed partial class Flow
            {
                [TransitionTo(Phase.Done, Phase.Draft)]
                public partial void Submit();
                public void Force() => State = Phase.Done;
            }
            """);
        await Assert.That(diagnostics.Count(diagnostic => diagnostic.Id == "TTSM002")).IsEqualTo(1);
    }

    [Test]
    public async Task RejectsUnsafeOrAmbiguousDeclarationsBeforeEmission()
    {
        const string submit = "[TransitionTo(P.B, P.A)] public partial void Submit();";
        const string typed = "[StateMachine<P, C>] public sealed partial class M";
        const string validate = "[StateMachine<P>(GenerateTransitionValidation = true)] public sealed partial class M";
        const string normal = "[StateMachine<P>] public sealed partial class M";
        const string graph = "[TransitionGraph<P>] [TransitionTo(P.B, P.A)]";
        const string commands = "[TransitionGraph<P, C>]";
        const string route = "[TransitionOn(C.Submit, P.B, P.A)]";
        const string empty = "public static partial class M;";
        const string guard = "[TransitionTo(P.B, P.A, Guard = nameof(Ok))] public partial void Submit();";
        var cases = new (string Declaration, string Message)[]
        {
            (typed + "{ [TransitionTo(P.B,P.A)] public partial void Unknown(); }", "C.Unknown"),
            (typed + "{ [TransitionTo(P.B,P.A)] public partial void Submit(int value); }", "parameterless"),
            (typed + "{" + submit + "[TransitionTo(P.B,P.A)] public partial void Alias(); }", "enum value"),
            (typed + "{" + submit + "public void Fire() {} }", "Fire"),
            (normal + "{" + submit + "public bool CanSubmit() => true; }", "explicit Guard"),
            (normal + "{ [TransitionTo(P.B,P.A)] public partial void Submit(int __source); }", "reserved"),
            (normal + "{ [TransitionTo(P.B,P.A)] public partial void Submit(ref int x); }", "by-value"),
            (normal + "{" + guard + "private Task<bool> Ok() => Task.FromResult(true); }", "asynchronous"),
            (normal + "{" + submit + "[OnEntry(P.B)] private ValueTask Enter() => default; }", "asynchronous"),
            (validate + "{" + guard + "private bool Ok() => true; }", "guards"),
            (validate + "{" + submit + "[OnExit(P.A)] private void Exit() {} }", "lifecycle"),
            (validate + "{" + submit + "public int EnsureTransition; }", "EnsureTransition"),
            (validate + "{ [TransitionTo(P.B,P.A)][TransitionOtherwiseTo(P.A,P.A)] public partial ValueTask SubmitAsync();" +
                " private bool CanSubmit() => true; }", "fallback"),
            (commands + empty, "TransitionOn"),
            (commands + "[TransitionTo(P.B,P.A)]" + empty, "TransitionOn"),
            (commands + "[TransitionFrom(P.A,P.B)]" + empty, "TransitionOn"),
            (commands + "[TransitionOn(P.A,P.B,P.A)]" + empty, "command"),
            (commands + "[TransitionOn((C)42,P.B,P.A)]" + empty, "command"),
            (commands + "[TransitionOn(C.Submit,P.B)]" + empty, "source"),
            (commands + "[TransitionOn(C.Submit,P.B,C.Submit)]" + empty, "source"),
            (commands + "[TransitionOn(C.Submit,C.Submit,P.A)]" + empty, "target"),
            (commands + route + "[TransitionOn(C.Alias,P.A,P.A)]" + empty, "repeat"),
            (commands + route + route + empty, "repeat"),
            (commands + route + "public static partial class M { public static int GetDestination; }", "GetDestination"),
            (commands + graph + empty, "exactly one"),
            (graph + route + empty, "TransitionOn"),
            (graph + "[TransitionFrom(P.A,P.B)]" + empty, "repeat"),
            (graph + "[TransitionFrom(P.B)]" + empty, "target"),
            (graph + "[TransitionFrom(C.Submit,P.A)]" + empty, "source"),
            (graph + "[TransitionFrom(P.B,C.Submit)]" + empty, "target"),
            (route + typed + "{" + submit + "}", "TransitionGraph"),
            (graph + "public sealed partial class M;", "static"),
            (graph + "[TransitionTo(P.B,P.A)] public static partial class M;", "repeat"),
            (graph + "[TransitionTo(P.A,P.B,Guard = \"Ok\")] public static partial class M;", "guards"),
            (graph + "public static partial class M { [OnEntry(P.B)] static void Enter() {} }", "lifecycle"),
            (graph + "public static partial class M { public static int CanTransition; }", "CanTransition"),
            ("[StateMachine<P>]" + typed + "{" + submit + "}", "exactly one"),
        };

        foreach (var (declaration, message) in cases)
        {
            var result = Generate("public enum P { A, B } public enum C { Submit, Alias = Submit } " + declaration);
            var errors = result.Diagnostics.Where(d => d.Id == "TTSM001").ToArray();
            await Assert.That(errors).HasSingleItem();
            await Assert.That(errors[0].GetMessage()).Contains(message);
            await Assert.That(result.Sources.Length).IsEqualTo(0);
        }
    }
}
