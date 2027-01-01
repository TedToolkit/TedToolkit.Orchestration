namespace TedToolkit.Orchestration.StateMachine.Tests;

public partial class StateMachineGeneratorTests
{
    [Test]
    public async Task MovesUseTheMatchingTriggerAndItsContextExactlyOnce()
    {
        var run = await Compile<Func<string>>("""
            public enum Phase { Fresh, Stale, Ready, Other }
            public record Evidence(bool Changed);

            [StateMachine<Phase>(GenerateMoveTo = true)]
            public sealed partial class Flow
            {
                public string Log = "";
                [TransitionTo(Phase.Ready, Phase.Fresh, Guard = nameof(Changed))]
                public partial void Restore(Evidence evidence);
                [TransitionTo(Phase.Ready, Phase.Stale)]
                public partial void Recover();
                [TransitionTo(Phase.Stale, Phase.Ready)]
                public partial void Expire();

                private bool Changed(Evidence evidence) { Log += "g"; return evidence.Changed; }
                [OnExit(Phase.Fresh)] private void Exit(Evidence evidence) => Log += evidence.Changed ? "x" : "!";
                [OnEntryFrom(Phase.Ready, nameof(Restore))] private void Enter() => Log += "r";
                [OnEntryFrom(Phase.Ready, nameof(Recover))] private void Recovered() => Log += "s";
            }
            public static class Scenario
            {
                public static string Run()
                {
                    var flow = new Flow(Phase.Fresh);
                    flow.Transitioned += (_, _) =>
                    {
                        try { flow.MoveTo(Phase.Other, new(true)); }
                        catch (ReentrantTriggerException) { flow.Log += "e"; }
                    };
                    flow.TransitionCompleted += (_, _) => flow.Log += "c";
                    if (flow.CanMoveTo(Phase.Other, new(true)) || !flow.CanMoveTo(Phase.Ready, new(true))
                        || flow.TryMoveTo(Phase.Ready, new(false)).Rejection != TriggerRejection.GuardRejected
                        || flow.State != Phase.Fresh) return "query";
                    flow.MoveTo(Phase.Ready, new(true));
                    if (!flow.TryMoveTo(Phase.Stale, new(false)).Succeeded) return "expire";
                    flow.MoveTo(Phase.Ready, new(false));
                    try { flow.MoveTo((Phase)99, new(true)); return "unknown"; }
                    catch (TriggerRejectedException e) when (e.Rejection == TriggerRejection.NotPermitted)
                    { return flow.Log; }
                }
            }
            """);
        await Assert.That(run()).IsEqualTo("gggxercecesc");
    }

    [Test]
    public async Task EnumCasesAndFallbackCannotRedirectAMoveOrBypassCallbacks()
    {
        var run = await Compile<Func<bool>>("""
            public enum Phase { Downloading, Ready, Available, Failed }
            public enum Outcome { @new = -1, Unavailable = 4, Error = 11 }

            [StateMachine<Phase>(GenerateMoveTo = true, GenerateTransitionMetadata = true)]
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
                        var wrong = target == Phase.Ready ? Phase.Failed : Phase.Ready;
                        if (flow.CanMoveTo(wrong, value) || flow.TryMoveTo(wrong, value).Succeeded
                            || flow.State != Phase.Downloading || flow.Calls != 0 || !flow.CanMoveTo(target, value)) return false;
                        flow.MoveTo(target, value);
                        if (flow.State != target || flow.Calls != (target == Phase.Ready ? 3 : 1)) return false;
                        var direct = new Flow(Phase.Downloading);
                        direct.Finish(value);
                        if (direct.State != target || direct.Calls != flow.Calls) return false;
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
            [StateMachine<Phase, Action>(GenerateTransitionValidation = true, GenerateMoveTo = true)]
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
                    var flow = new Flow(Phase.Paused);
                    if (flow.TryMoveTo(Phase.Done).Succeeded || flow.State != Phase.Paused) return false;
                    flow.MoveTo(Phase.New);
                    if (!flow.CanMoveTo(Phase.Done) || Flow.GetDestination(Phase.New, Action.Submit) != Phase.Done ||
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
    public async Task AsyncMoveHonorsCancellationGuardsAndTheSelectedFallback()
    {
        var run = await Compile<Func<Task<bool>>>("""
            public enum Phase { Open, Accepted, Deferred }
            [StateMachine<Phase>(GenerateMoveTo = true)]
            public sealed partial class Flow
            {
                public int Calls, Entries;
                [TransitionTo(Phase.Accepted, Phase.Open, Guard = nameof(Allowed))]
                [TransitionOtherwiseTo(Phase.Deferred, Phase.Open)]
                public partial ValueTask DecideAsync(string? evidence, CancellationToken token = default);
                [TransitionTo(Phase.Open, Phase.Accepted, Phase.Deferred)]
                public partial void Reset();
                private async ValueTask<bool> Allowed(string? evidence, CancellationToken token)
                {
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    Calls++;
                    return evidence != null;
                }
                [OnEntry(Phase.Deferred)]
                private void Defer() => Entries++;
            }
            public static class Scenario
            {
                public static async Task<bool> Run()
                {
                    var flow = new Flow(Phase.Open);
                    try { await flow.MoveToAsync(Phase.Accepted, "x", new CancellationToken(true)); return false; }
                    catch (OperationCanceledException) { }
                    if (await flow.CanMoveToAsync(Phase.Deferred, "x") ||
                        (await flow.TryMoveToAsync(Phase.Accepted, null)).Rejection != TriggerRejection.GuardRejected ||
                        flow.State != Phase.Open || flow.Entries != 0 || flow.Calls != 2) return false;
                    await flow.MoveToAsync(Phase.Deferred, null);
                    if (flow.Entries != 1 || flow.Calls != 3) return false;
                    await flow.MoveToAsync(Phase.Open, null);
                    await flow.DecideAsync("x");
                    return flow.State == Phase.Accepted && flow.Calls == 4;
                }
            }
            """);
        await Assert.That(await run()).IsTrue();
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
                    if (flow.CanApply(C.Unknown) || flow.TryApply(C.Unknown).Rejection != TriggerRejection.GuardRejected)
                        return false;
                    flow.Apply(C.Second);
                    flow.Apply(C.First);
                    return flow.State == P.A && typeof(Flow).GetMethod("MoveTo") is null;
                }
            }
            """);
        await Assert.That(run()).IsTrue();
    }

    [Test]
    public async Task RequiredCancellationFlowsThroughEnumMovesWithoutAHiddenDefault()
    {
        var run = await Compile<Func<Task<bool>>>("""
            public enum P { A, B }
            public enum Choice { Accept }
            [StateMachine<P>(GenerateMoveTo = true)]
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
                    await flow.MoveToAsync(P.B, Choice.Accept, token);
                    return flow.Received == token && !typeof(Flow).GetMethod("MoveToAsync")!.GetParameters()[2].IsOptional;
                }
            }
            """);
        await Assert.That(await run()).IsTrue();
    }

    [Test]
    public async Task RejectsAmbiguousMovesAndInvalidEnumCases()
    {
        const string move = "[StateMachine<P>(GenerateMoveTo = true)]";
        const string normal = "[StateMachine<P>]";
        const string typed = "[StateMachine<P,C>(GenerateTransitionValidation = true)]";
        const string first = "[TransitionWhen(P.B, P.A, C.Start)]";
        const string start = "[TransitionTo(P.B, P.A)] public partial void Start();";
        const string apply = "public partial void Apply(C value);";
        var cases = new (string Attribute, string Members, string Message)[]
        {
            (move, start + "[TransitionTo(P.B,P.A)] public partial void Other();", "ambiguous"),
            (move, start + " public int CanMoveTo;", "CanMoveTo"),
            (move, "[TransitionTo(P.B,P.A)] public partial void Start(int i, int j);", "shared context"),
            (move, "[TransitionTo(P.B,P.A)] public partial void Start(string i);" +
                "[TransitionTo(P.A,P.B)] public partial void End(string? j);", "shared context"),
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
