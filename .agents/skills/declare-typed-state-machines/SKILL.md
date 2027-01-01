---
name: declare-typed-state-machines
description: >-
  Use TedToolkit.Orchestration.StateMachine for compile-time enum-based transitions with guards, lifecycle callbacks, and trigger APIs.
---

# Declare Typed State Machines

Start with a transition table of current state, trigger, guard, destination, and side effects. Use it to distinguish unhandled triggers from expected guard rejection.

## Workflow

- Model states and triggers explicitly. Declare routes and guards in the machine definition and build to validate unsupported or ambiguous transitions.
- For snapshot validation alone, use a static partial `[TransitionGraph<TState>]` with `[TransitionTo(destination, sources...)]` or `[TransitionFrom(source, destinations...)]`. Call `CanTransition` or `EnsureTransition`. Add `GenerateTransitionMetadata = true` only if callers need to enumerate edges.
- For command lookup without execution, use a static partial `[TransitionGraph<TState, TTrigger>]` with `[TransitionOn(command, destination, sources...)]`. Check specific commands with `TryGetDestination` or `GetDestination`. Preserve one destination per source and command.
- For executable machines, select `public partial void` for synchronous routes or `public partial ValueTask` for routes that can await. Synchronous triggers reserve `Can<Trigger>`, so give guards a distinct explicit name.
- Use `[StateMachine<TState, TTrigger>]` for parameterless commands named after trigger enum members. Choose strict, Try or Can dispatch. Use the Async suffix on enum dispatch if any trigger returns ValueTask.
- Enable `GenerateTransitionValidation` only on machines without guards, enum conditions, fallback routes or lifecycle hooks. Typed machines get `TryGetDestination` and strict `GetDestination`. Query guarded availability through the generated instance methods.
- Use `[TransitionWhen(destination, source, enumValue)]` for a trigger taking an enum, with an optional trailing cancellation token. Reserve `TransitionOtherwiseTo` for the unmatched case.
- Verify a successful route, a rejected guard, and relevant entry or exit ordering using the generated consumer API.

## Example

```csharp
var door = new DoorMachine();
door.TransitionCompleted += (_, transition) =>
    Console.WriteLine($"{transition.Source} -> {transition.Destination}");
await door.OpenAsync();
```

## Check the result

Test the initial state, a valid transition, and a guard rejection. Assert observable entry/exit effects and transition notification order. See [the complete door example](references/door-example.md) for generated declarations.
