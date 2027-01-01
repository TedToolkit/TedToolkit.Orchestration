namespace TedToolkit.Orchestration.StateMachine.Tests;

public partial class StateMachineGeneratorTests
{
    [Test]
    public async Task EnumCasesAndFallbackRunOnlySelectedCallbacks()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { Downloading, Ready, Available, Failed }
            public enum Outcome { @new = -1, Unavailable = 4, Error = 11 }

            [StateMachine<Phase>(GenerateTransitionMetadata = true)]
            public sealed partial class Flow
            {
                public int Calls;
                [TransitionWhen(Phase.Ready, Phase.Downloading, Outcome.@new)]
                [TransitionWhen(Phase.Available, Phase.Downloading, Outcome.Unavailable)]
                [TransitionOtherwiseTo(Phase.Failed, Phase.Downloading)]
                public partial void Finish(Outcome @event);
                [OnExit(Phase.Downloading)] private void Exit() => Calls++;
                [OnEntry(Phase.Ready)] private void Enter(Outcome @event) => Calls += 2;
            }
            public static class Scenario
            {
                public static bool Run()
                {
                    if (Flow.Transitions[0].When is not Outcome.@new || Flow.Transitions[0].Guard != null
                        || !Flow.Transitions[2].IsFallback || Flow.Transitions[2].When != null) return false;
                    foreach (var (value, target) in new[] { (Outcome.@new, Phase.Ready),
                        (Outcome.Unavailable, Phase.Available), (Outcome.Error, Phase.Failed), ((Outcome)91, Phase.Failed) })
                    {
                        var flow = new Flow(Phase.Downloading);
                        if (!flow.CanFinish(value) || flow.Calls != 0) return false;
                        flow.Finish(value);
                        if (flow.State != target || flow.Calls != (target == Phase.Ready ? 3 : 1)) return false;
                    }
                    return true;
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task StrictLookupUsesTheSameTypedRoutesAsTryLookup()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { New, Paused, Done }
            public enum Action { Submit, Other }
            [StateMachine<Phase, Action>(GenerateTransitionValidation = true)]
            public sealed partial class Flow
            {
                [TransitionTo(Phase.Done, Phase.New)]
                [TransitionTo(Phase.New, Phase.Paused)]
                public partial void Submit();
            }
            public static class Scenario
            {
                public static bool Run()
                {
                    if (Flow.GetDestination(Phase.New, Action.Submit) != Phase.Done ||
                        Flow.GetDestination(Phase.Paused, Action.Submit) != Phase.New) return false;
                    try { Flow.GetDestination(Phase.Done, Action.Other); return false; }
                    catch (TriggerRejectedException ex)
                    {
                        return ex.Trigger == "Other" && ex.State is Phase.Done && ex.Rejection == TriggerRejection.NotPermitted;
                    }
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }
    [Test]
    public async Task CasesWithoutFallbackRejectOtherValuesAndKeepSourceSpecificRoutes()
    {
        var run = await Compile<Func<bool>>("""
            public enum P { A, B }
            public enum C { First, Second, Unknown }
            [StateMachine<P>]
            public sealed partial class Flow
            {
                [TransitionWhen(P.B, P.A, C.First)]
                [TransitionWhen(P.B, P.A, C.Second)]
                [TransitionWhen(P.A, P.B, C.First)]
                public partial void Apply(C value);
            }
            public static class Scenario
            {
                public static bool Run()
                {
                    var flow = new Flow(P.A);
                    if (!flow.CanApply(C.First) || !flow.CanApply(C.Second) || flow.CanApply(C.Unknown)
                        || flow.TryApply(C.Unknown).Rejection != TriggerRejection.GuardRejected)
                        return false;
                    flow.Apply(C.Second);
                    flow.Apply(C.First);
                    return flow.State == P.A;
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task AsyncEnumTriggerForwardsCancellationToEntry()
    {
        var run = await Compile<Func<Task<bool>>>("""
            public enum P { A, B }
            public enum Choice { Accept }
            [StateMachine<P>]
            public sealed partial class Flow
            {
                public CancellationToken Received;
                [TransitionWhen(P.B, P.A, Choice.Accept)]
                public partial ValueTask FinishAsync(Choice choice, CancellationToken token);
                [OnEntry(P.B)] private void Enter(CancellationToken token) => Received = token;
            }
            public static class Scenario
            {
                public static async Task<bool> Run()
                {
                    var token = new CancellationToken(true);
                    var flow = new Flow(P.A);
                    await flow.FinishAsync(Choice.Accept, token);
                    return flow.Received == token && flow.State == P.B;
                }
            }
            """);
        await Assert.That(await run()).IsTrue();
    }

    [Test]
    public async Task RejectsInvalidEnumCasesAndLookupCollisions()
    {
        const string normal = "[StateMachine<P>]";
        const string typed = "[StateMachine<P,C>(GenerateTransitionValidation = true)]";
        const string first = "[TransitionWhen(P.B, P.A, C.Start)]";
        const string start = "[TransitionTo(P.B, P.A)] public partial void Start();";
        const string apply = "public partial void Apply(C value);";
        var cases = new (string Attribute, string Members, string Message)[]
        {
            (typed, start + " public int GetDestination;", "GetDestination"),
            (normal, first + "[TransitionWhen(P.A, P.A, C.Alias)]" + apply, "duplicate"),
            (normal, first + "[TransitionTo(P.A, P.A)]" + apply, "cannot mix"),
            (normal, first + "public partial void Apply();", "enum parameter"),
            (normal, first + "public partial void Apply(C c, int i);", "enum parameter"),
            (normal, "[TransitionWhen(P.A, P.B, P.B)]" + apply, "matching named"),
            (normal, "[TransitionWhen(P.A, P.B, (C)91)]" + apply, "matching named"),
            (normal, "[TransitionWhen(P.A, C.Start, C.Start)]" + apply, "source"),
            ("[StateMachine<P>(GenerateTransitionValidation = true)]", first + apply, "TransitionWhen"),
        };
        foreach (var (attribute, members, message) in cases)
        {
            var result = Generate("public enum P { A, B } public enum C { Start, Alias = Start } " +
                attribute + " public sealed partial class Flow {" + members + "}");
            var errors = result.Diagnostics.Where(d => d.Id == "TTSM001").ToArray();
            await Assert.That(errors).HasSingleItem();
            await Assert.That(errors[0].GetMessage()).Contains(message);
            await Assert.That(result.Sources.Length).IsEqualTo(0);
        }
    }
}
