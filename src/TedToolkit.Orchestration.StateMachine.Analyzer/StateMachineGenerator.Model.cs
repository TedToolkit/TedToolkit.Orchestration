using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TedToolkit.Orchestration.StateMachine.Analyzer;

public sealed partial class StateMachineGenerator
{
    private const string TransitionAttributeName = "TedToolkit.Orchestration.StateMachine.TransitionToAttribute";
    private const string WhenAttributeName = RuntimeNamespace + ".TransitionWhenAttribute";
    private const string OtherwiseAttributeName = "TedToolkit.Orchestration.StateMachine.TransitionOtherwiseToAttribute";
    private const string OnEntryAttributeName = "TedToolkit.Orchestration.StateMachine.OnEntryAttribute";
    private const string OnEntryFromAttributeName = "TedToolkit.Orchestration.StateMachine.OnEntryFromAttribute";
    private const string OnExitAttributeName = "TedToolkit.Orchestration.StateMachine.OnExitAttribute";
    private const string CancellationTokenName = "System.Threading.CancellationToken";

    private static readonly string[] ReservedMemberNames =
    [
        "State",
        "Transitioned",
        "TransitionCompleted",
        "RaiseTransitioned",
        "RaiseTransitionCompleted",
        "IsConsumerCallbackActive",
        "EnterConsumerCallback",
    ];

    private static bool TryCreateModel(INamedTypeSymbol machine, AttributeData[] attributes, out MachineModel? model, out string error)
    {
        model = null;
        error = "";
        if (attributes.Length != 1)
            return Fail("declare exactly one StateMachine or TransitionGraph attribute", out error);

        var attribute = attributes[0];
        var type = attribute.AttributeClass!;
        var graph = type.MetadataName == "TransitionGraphAttribute`1";
        if (machine.TypeKind != TypeKind.Class || machine.IsFileLocal || machine.ContainingType is not null ||
            machine.Arity != 0 || (graph ? !machine.IsStatic : machine.IsStatic || machine.IsAbstract || !machine.IsSealed))
            return Fail(graph ? "use a static, non-generic, top-level partial class for a transition graph"
                : "use a sealed, non-generic, top-level partial class", out error);
        if (machine.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<ClassDeclarationSyntax>().Any(declaration => !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
            return Fail("declare the state machine class partial", out error);
        if (machine.BaseType is not { SpecialType: SpecialType.System_Object })
            return Fail("remove the explicit base class; the generator supplies StateMachine<TState>", out error);
        if (type.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Enum } stateType)
            return Fail("use an enum state type", out error);
        var triggerType = type.TypeArguments.Length == 2 ? type.TypeArguments[1] as INamedTypeSymbol : null;
        if (type.TypeArguments.Length == 2 && triggerType?.TypeKind != TypeKind.Enum)
            return Fail("use an enum trigger type", out error);

        bool Enabled(string name) => attribute.NamedArguments.Any(pair => pair.Key == name && pair.Value.Value is true);
        var metadata = Enabled("GenerateTransitionMetadata");
        var validation = graph || Enabled("GenerateTransitionValidation");
        var classRoutes = machine.GetAttributes().Where(item => item.AttributeClass?.ToDisplayString() == TransitionAttributeName).ToArray();
        if (graph)
        {
            if (classRoutes.Length == 0)
                return Fail("declare at least one class-level TransitionTo on a transition graph", out error);
            if (machine.GetMembers().OfType<IMethodSymbol>().SelectMany(method => method.GetAttributes()).Any(item =>
                item.AttributeClass?.ToDisplayString() is TransitionAttributeName or WhenAttributeName or OtherwiseAttributeName or
                    OnEntryAttributeName or OnEntryFromAttributeName or OnExitAttributeName))
                return Fail("a transition graph cannot declare trigger methods or lifecycle handlers", out error);
            if (!TryReadRoutes(classRoutes, stateType, "transition graph", out var edges, out error)) return false;
            if (edges.GroupBy(edge => (edge.Source, edge.Target)).Any(group => group.Count() > 1))
                return Fail("a transition graph cannot repeat a source and destination pair", out error);
            model = new MachineModel(machine, stateType, null, [], metadata, validation, null, edges);
            return ValidateMembers(model, out error);
        }
        if (classRoutes.Length != 0)
            return Fail("class-level TransitionTo requires a TransitionGraph", out error);

        string? initialState = null;
        if (attribute.ConstructorArguments.Length == 1 &&
            !TryStateName(attribute.ConstructorArguments[0], stateType, out initialState))
            return Fail($"the initial state must be a named {stateType.Name} member", out error);
        if (machine.InstanceConstructors.Any(constructor =>
                !constructor.IsImplicitlyDeclared && constructor.Parameters.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, stateType)))
            return Fail("remove the constructor that only takes the initial state; the generator supplies it", out error);
        if (initialState is not null && machine.InstanceConstructors.Any(constructor =>
                !constructor.IsImplicitlyDeclared && constructor.Parameters.Length == 0))
            return Fail("remove the parameterless constructor; the generator supplies it when the StateMachine attribute declares an initial state", out error);
        var triggers = new List<TriggerModel>();
        var stems = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in machine.GetMembers().OfType<IMethodSymbol>())
        {
            var routeAttributes = method.GetAttributes().Where(attribute =>
                attribute.AttributeClass?.ToDisplayString() is TransitionAttributeName or WhenAttributeName or OtherwiseAttributeName).ToArray();
            if (routeAttributes.Length == 0) continue;
            if (!TryCreateTrigger(machine, stateType, method, routeAttributes, out var trigger, out error)) return false;
            if (!stems.Add(trigger!.Stem))
                return Fail($"trigger names must be unique after removing the Async suffix ('{trigger.Stem}')", out error);
            triggers.Add(trigger);
        }
        if (triggers.Count == 0)
            return Fail("declare at least one partial trigger with TransitionTo or TransitionWhen", out error);
        if (!TryApplyLifecycle(machine, stateType, triggers, out error)) return false;

        model = new MachineModel(machine, stateType, initialState, triggers, metadata, validation, triggerType, null)
        {
            GenerateMoveTo = Enabled("GenerateMoveTo"),
        };
        return ValidateMembers(model, out error);
    }

    private static bool ValidateMembers(MachineModel model, out string error)
    {
        var machine = model.Machine;
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool Conflicts(string name) => machine.Name == name || machine.GetMembers(name).Length != 0 || !names.Add(name);

        if (model.GenerateMetadata && Conflicts("Transitions"))
            return Fail("the generated transition metadata reserves the name 'Transitions'", out error);
        if (model.GenerateValidation)
        {
            if (model.Routes.Any(route => route.GuardName is not null || route.Guard is not null ||
                    route.When is not null || route.IsFallback || route.HasHandler))
                return Fail("static transition validation cannot bypass guards, TransitionWhen, fallback routes or lifecycle handlers", out error);
            if (Conflicts("CanTransition") || Conflicts("EnsureTransition") ||
                model.TriggerType is not null && (Conflicts("TryGetDestination") || Conflicts("GetDestination")))
                return Fail("rename members that collide with CanTransition, EnsureTransition, GetDestination or TryGetDestination", out error);
        }

        if (!model.IsGraph)
        {
            foreach (var reservedName in ReservedMemberNames)
                if (Conflicts(reservedName))
                    return Fail($"rename member '{reservedName}'; the generated state machine reserves that name", out error);
        }

        if (model.TriggerType is not null && (Conflicts(model.FireName) ||
            Conflicts("Try" + model.FireName) || Conflicts("Can" + model.FireName)))
            return Fail($"rename members that collide with {model.FireName}, Try{model.FireName} or Can{model.FireName}", out error);

        if (model.GenerateMoveTo)
        {
            if (Conflicts(model.MoveName) || Conflicts("Try" + model.MoveName) || Conflicts("Can" + model.MoveName))
                return Fail($"rename members that collide with {model.MoveName}, Try{model.MoveName} or Can{model.MoveName}", out error);
            if (!ValidateMoves(model, out error)) return false;
        }

        var values = new HashSet<object>();
        foreach (var trigger in model.Triggers)
        {
            if (trigger.Method.Parameters.Any(parameter => parameter.Name is "__source" or "__result" ||
                    trigger.HasGuards && parameter.Name is "__matches" or "__target"))
                return Fail($"trigger '{trigger.Method.Name}' has a parameter reserved by generated dispatch", out error);
            if (Conflicts(trigger.TryName) || Conflicts(trigger.CanName))
                return Fail($"rename members that collide with generated '{trigger.TryName}' or '{trigger.CanName}'", out error);
            if (trigger.FilterDestination &&
                (Conflicts("__" + trigger.TryName) || Conflicts("__" + trigger.CanName)))
                return Fail($"rename members that collide with destination dispatch for '{trigger.Method.Name}'", out error);
            if (!trigger.IsAsync && trigger.Routes.Any(route => route.IsAsync))
                return Fail($"synchronous trigger '{trigger.Method.Name}' cannot use an asynchronous guard or lifecycle handler", out error);
            if (model.TriggerType is not { } type) continue;
            if (trigger.Method.Parameters.Length != 0)
                return Fail($"enum dispatch requires parameterless triggers; '{trigger.Method.Name}' has parameters", out error);
            var member = type.GetMembers(trigger.Stem).OfType<IFieldSymbol>().FirstOrDefault(field => field.HasConstantValue);
            if (member?.ConstantValue is not { } value)
                return Fail($"trigger '{trigger.Method.Name}' requires enum member '{type.Name}.{trigger.Stem}'", out error);
            if (!values.Add(value))
                return Fail($"more than one trigger maps to the enum value of '{type.Name}.{trigger.Stem}'", out error);
        }

        error = "";
        return true;
    }

    private static bool ValidateMoves(MachineModel model, out string error)
    {
        model.Moves = model.Triggers.SelectMany(trigger => trigger.Routes
            .Select(route => (route.Source, route.Target, Trigger: trigger))).Distinct().ToArray();
        var duplicate = model.Moves.GroupBy(edge => (edge.Source, edge.Target)).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            return Fail($"MoveTo is ambiguous from {duplicate.Key.Source} to {duplicate.Key.Target}: multiple triggers declare this edge", out error);

        foreach (var trigger in model.Triggers)
        {
            var parameters = trigger.Method.Parameters;
            var context = parameters.Where(p => !IsCancellationToken(p.Type)).ToArray();
            if (context.Length > 1 || context.Length == 1 && model.MoveContext is not null &&
                !SymbolEqualityComparer.IncludeNullability.Equals(model.MoveContext, context[0].Type))
                return Fail("MoveTo triggers must use a single shared context type or no context, plus an optional CancellationToken", out error);
            if (context.Length == 1) model.MoveContext = context[0].Type;
            if (parameters.Length > context.Length && model.MoveCancellation?.HasExplicitDefaultValue != false)
                model.MoveCancellation = parameters.Last();
            trigger.FilterDestination = trigger.Routes.GroupBy(route => route.Source)
                .Any(group => group.Select(route => route.Target).Distinct().Skip(1).Any());
            if (trigger.FilterDestination && parameters.Any(parameter => parameter.Name == "__destination"))
                return Fail("rename the parameter '__destination' reserved by MoveTo dispatch", out error);
        }
        error = "";
        return true;
    }

    private static bool TryCreateTrigger(INamedTypeSymbol machine, INamedTypeSymbol stateType, IMethodSymbol method,
        AttributeData[] attributes, out TriggerModel? trigger, out string error)
    {
        trigger = null;
        error = "";
        if (method.DeclaredAccessibility != Accessibility.Public || method.IsStatic || method.IsAbstract ||
            method.IsVirtual || method.IsGenericMethod || !method.IsPartialDefinition || method.PartialImplementationPart is not null)
            return Fail($"trigger '{method.Name}' must be a public, non-static partial method declaration without a body", out error);
        if (!method.ReturnsVoid && !IsValueTask(method.ReturnType))
            return Fail($"trigger '{method.Name}' must return ValueTask or void", out error);
        if (method.Parameters.Any(parameter => parameter.RefKind != RefKind.None || parameter.Type.IsRefLikeType ||
            parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer))
            return Fail($"trigger '{method.Name}' parameters must be supported by-value values", out error);
        var cancellation = method.Parameters.Where(parameter => IsCancellationToken(parameter.Type)).ToArray();
        if (cancellation.Length > 1 || cancellation.Length == 1 && !SymbolEqualityComparer.Default.Equals(cancellation[0], method.Parameters.Last()))
            return Fail($"trigger '{method.Name}' may have one CancellationToken as its final parameter", out error);
        if (method.Parameters.Any(parameter => parameter.HasExplicitDefaultValue && !IsCancellationToken(parameter.Type)))
            return Fail($"trigger '{method.Name}' only supports a default value on its final CancellationToken", out error);

        if (!TryReadRoutes(attributes, stateType, $"trigger '{method.Name}'", out var routes, out error, method)) return false;
        var stem = method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name.Substring(0, method.Name.Length - 5) : method.Name;
        CallbackModel? convention = null;
        var conventionName = "Can" + stem;
        if (machine.GetMembers(conventionName).OfType<IMethodSymbol>().Any())
        {
            if (method.ReturnsVoid)
                return Fail($"'{conventionName}' is generated for the synchronous trigger. Use an explicit Guard with a different name", out error);
            if (!TryResolveGuard(machine, method, conventionName, out convention, out error)) return false;
        }

        foreach (var group in routes.GroupBy(route => route.Source, StringComparer.Ordinal))
        {
            var candidates = group.Where(route => !route.IsFallback).ToArray();
            var fallbacks = group.Where(route => route.IsFallback).ToArray();
            if (fallbacks.Length > 1)
                return Fail($"trigger '{method.Name}' has more than one otherwise transition from {group.Key}", out error);
            if (candidates.Length == 0)
                return Fail($"trigger '{method.Name}' has an otherwise transition without a guarded candidate from {group.Key}", out error);
            if (candidates.Any(route => route.When is not null))
            {
                if (convention is not null || candidates.Any(route => route.When is null))
                    return Fail($"trigger '{method.Name}' cannot mix TransitionWhen with other candidates or a convention guard from {group.Key}", out error);
                if (candidates.Select(route => route.When).Distinct().Count() != candidates.Length)
                    return Fail($"trigger '{method.Name}' has duplicate TransitionWhen values from {group.Key}", out error);
                continue;
            }
            if (candidates.Length == 1 && candidates[0].GuardName is null && convention is not null)
                candidates[0].Guard = convention;
            if (candidates.Length > 1 && candidates.Any(route => route.GuardName is null))
                return Fail($"trigger '{method.Name}' has multiple targets from {group.Key}; every candidate needs an explicit Guard", out error);
            if (fallbacks.Length == 1 && candidates.Any(route => route.GuardName is null && route.Guard is null))
                return Fail($"trigger '{method.Name}' has an otherwise transition after an unconditional candidate from {group.Key}", out error);
        }

        foreach (var route in routes.Where(route => !route.IsFallback && route.Guard is null && route.GuardName is not null))
        {
            if (!TryResolveGuard(machine, method, route.GuardName!, out var guard, out error)) return false;
            route.Guard = guard;
        }

        if (routes.GroupBy(route => (route.Source, route.Target, route.IsFallback, route.GuardName, route.When)).Any(group => group.Count() > 1))
            return Fail($"trigger '{method.Name}' declares the same transition more than once", out error);

        trigger = new TriggerModel(method, stem, routes);
        return true;
    }

    private static bool TryReadRoutes(AttributeData[] attributes, INamedTypeSymbol stateType, string owner,
        out List<RouteModel> routes, out string error, IMethodSymbol? trigger = null)
    {
        error = "";
        routes = new List<RouteModel>();
        foreach (var attribute in attributes)
        {
            var kind = attribute.AttributeClass?.ToDisplayString();
            var fallback = kind == OtherwiseAttributeName;
            var args = attribute.ConstructorArguments;
            if (args.Length != (kind == WhenAttributeName ? 3 : 2) || !TryStateName(args[0], stateType, out var target))
                return Fail($"{owner} has a target that is not a named {stateType.Name} member", out error);
            if (kind == WhenAttributeName)
            {
                if (!TryStateName(args[1], stateType, out var from))
                    return Fail($"{owner} has a source that is not a named {stateType.Name} member", out error);
                if (trigger is null || trigger.Parameters.Length is < 1 or > 2 ||
                    trigger.Parameters.Length == 2 && !IsCancellationToken(trigger.Parameters[1].Type) ||
                    trigger.Parameters[0].Type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType ||
                    !TryStateName(args[2], enumType, out var value))
                    return Fail($"{owner} requires one enum parameter and a matching named TransitionWhen value", out error);
                routes.Add(new RouteModel(from, target, null, false) { When = value });
                continue;
            }
            var sources = args[1];
            if (sources.Kind != TypedConstantKind.Array || sources.Values.IsDefaultOrEmpty)
                return Fail($"{owner} must declare at least one source state", out error);
            string? guardName = null;
            if (!fallback)
                guardName = attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Guard").Value.Value as string;
            foreach (var source in sources.Values)
            {
                if (!TryStateName(source, stateType, out var sourceName))
                    return Fail($"{owner} has a source that is not a named {stateType.Name} member", out error);
                routes.Add(new RouteModel(sourceName, target, guardName, fallback));
            }
        }

        return true;
    }

    private static bool TryResolveGuard(INamedTypeSymbol machine, IMethodSymbol trigger, string name,
        out CallbackModel? guard, out string error)
    {
        guard = null;
        error = "";
        var compatible = new List<CallbackModel>();
        foreach (var method in machine.GetMembers(name).OfType<IMethodSymbol>())
        {
            if (method.IsGenericMethod || method.RefKind != RefKind.None) continue;
            var isAsync = IsValueTaskOfBoolean(method.ReturnType) || IsTaskOfBoolean(method.ReturnType);
            if (!isAsync && method.ReturnType.SpecialType != SpecialType.System_Boolean) continue;
            if (TryBindParameters(trigger, method, out var arguments))
                compatible.Add(new CallbackModel(method, arguments, isAsync));
        }
        if (compatible.Count != 1)
            return Fail($"guard '{name}' for trigger '{trigger.Name}' must resolve to one bool, Task<bool>, or ValueTask<bool> method whose parameters bind by name and type", out error);
        guard = compatible[0];
        return true;
    }

    private static bool TryApplyLifecycle(INamedTypeSymbol machine, INamedTypeSymbol stateType,
        IReadOnlyList<TriggerModel> triggers, out string error)
    {
        var declarations = new List<LifecycleDeclaration>();
        foreach (var method in machine.GetMembers().OfType<IMethodSymbol>())
        {
            foreach (var attribute in method.GetAttributes())
            {
                var name = attribute.AttributeClass?.ToDisplayString();
                if (name is not (OnEntryAttributeName or OnEntryFromAttributeName or OnExitAttributeName)) continue;
                if (!TryAddLifecycleDeclarations(method, attribute, stateType, triggers, declarations, out error))
                    return false;
            }
        }

        foreach (var trigger in triggers)
        {
            foreach (var route in trigger.Routes)
            {
                if (!TryResolveLifecycleAction(declarations, LifecycleKind.Exit, route.Source, null, trigger.Method,
                        out var exitAction, out error) ||
                    !TryResolveLifecycleAction(declarations, LifecycleKind.Entry, route.Target, null, trigger.Method,
                        out var entryAction, out error) ||
                    !TryResolveLifecycleAction(declarations, LifecycleKind.EntryFrom, route.Target,
                        trigger.Method.Name, trigger.Method, out var entryFromAction, out error))
                    return false;
                route.ExitAction = exitAction;
                route.EntryAction = entryAction;
                route.EntryFromAction = entryFromAction;
            }
        }

        var unused = declarations.FirstOrDefault(declaration => !declaration.Matched);
        if (unused is not null)
            return Fail($"lifecycle handler '{unused.Method.Name}' targets {unused.State}, but no transition uses that lifecycle declaration", out error);
        error = "";
        return true;
    }

    private static bool TryAddLifecycleDeclarations(IMethodSymbol method, AttributeData attribute,
        INamedTypeSymbol stateType, IReadOnlyList<TriggerModel> triggers, ICollection<LifecycleDeclaration> declarations,
        out string error)
    {
        var attributeName = attribute.AttributeClass?.ToDisplayString();
        if (attributeName == OnEntryFromAttributeName)
            return TryAddEntryFromDeclarations(method, attribute, stateType, triggers, declarations, out error);

        if (attribute.ConstructorArguments.Length != 1 ||
            attribute.ConstructorArguments[0] is not { Kind: TypedConstantKind.Array } states ||
            states.Values.IsDefaultOrEmpty)
            return Fail($"lifecycle handler '{method.Name}' must declare at least one state", out error);
        var kind = attributeName == OnExitAttributeName ? LifecycleKind.Exit : LifecycleKind.Entry;
        foreach (var state in states.Values)
        {
            if (!TryStateName(state, stateType, out var stateName))
                return Fail($"lifecycle handler '{method.Name}' contains a state that is not a named {stateType.Name} member", out error);
            declarations.Add(new LifecycleDeclaration(method, kind, stateName, null));
        }
        error = "";
        return true;
    }

    private static bool TryAddEntryFromDeclarations(IMethodSymbol method, AttributeData attribute,
        INamedTypeSymbol stateType, IReadOnlyList<TriggerModel> triggers, ICollection<LifecycleDeclaration> declarations,
        out string error)
    {
        if (attribute.ConstructorArguments.Length != 2 ||
            !TryStateName(attribute.ConstructorArguments[0], stateType, out var state) ||
            attribute.ConstructorArguments[1] is not { Kind: TypedConstantKind.Array } triggerConstants ||
            triggerConstants.Values.IsDefaultOrEmpty)
            return Fail($"lifecycle handler '{method.Name}' must declare one target state and at least one trigger", out error);

        foreach (var triggerConstant in triggerConstants.Values)
        {
            if (triggerConstant.Value is not string triggerName || string.IsNullOrWhiteSpace(triggerName))
                return Fail($"lifecycle handler '{method.Name}' contains an invalid trigger name", out error);
            var trigger = triggers.SingleOrDefault(candidate => candidate.Method.Name == triggerName);
            if (trigger is null)
                return Fail($"lifecycle handler '{method.Name}' references '{triggerName}', which is not a declared trigger", out error);
            if (!trigger.Routes.Any(route => route.Target == state))
                return Fail($"trigger '{triggerName}' does not enter {state} for lifecycle handler '{method.Name}'", out error);
            declarations.Add(new LifecycleDeclaration(method, LifecycleKind.EntryFrom, state, triggerName));
        }
        error = "";
        return true;
    }

    private static bool TryResolveLifecycleAction(IReadOnlyList<LifecycleDeclaration> declarations,
        LifecycleKind kind, string state, string? triggerName, IMethodSymbol trigger, out CallbackModel? action,
        out string error)
    {
        action = null;
        var matches = declarations.Where(declaration => declaration.Kind == kind && declaration.State == state &&
            declaration.TriggerName == triggerName).ToArray();
        if (matches.Length > 1)
            return Fail($"more than one {kind} handler applies to trigger '{trigger.Name}' and state {state}", out error);
        if (matches.Length == 0)
        {
            error = "";
            return true;
        }

        matches[0].Matched = true;
        return TryCreateLifecycleAction(matches[0].Method, trigger, out action, out error);
    }

    private static bool TryCreateLifecycleAction(IMethodSymbol method, IMethodSymbol trigger,
        out CallbackModel? action, out string error)
    {
        action = null;
        error = "";
        if (method.IsStatic || method.IsAbstract || method.IsVirtual || method.IsGenericMethod ||
            method.IsPartialDefinition || method.PartialDefinitionPart is not null || method.RefKind != RefKind.None)
            return Fail($"lifecycle handler '{method.Name}' must be a non-static, non-generic method with a body", out error);
        if (method.IsAsync && method.ReturnsVoid)
            return Fail($"lifecycle handler '{method.Name}' cannot be async void", out error);
        var isAsync = IsValueTask(method.ReturnType) || IsTask(method.ReturnType);
        if (!isAsync && !method.ReturnsVoid)
            return Fail($"lifecycle handler '{method.Name}' must return void, Task, or ValueTask", out error);
        if (!TryBindParameters(trigger, method, out var arguments))
            return Fail($"lifecycle handler '{method.Name}' parameters must bind by name and type to trigger '{trigger.Name}'", out error);
        action = new CallbackModel(method, arguments, isAsync);
        return true;
    }

    private static bool TryBindParameters(IMethodSymbol trigger, IMethodSymbol target,
        out IReadOnlyList<IParameterSymbol?> arguments)
    {
        var bound = new List<IParameterSymbol?>();
        foreach (var parameter in target.Parameters)
        {
            if (parameter.RefKind != RefKind.None)
            {
                arguments = Array.Empty<IParameterSymbol?>();
                return false;
            }
            if (IsCancellationToken(parameter.Type))
            {
                bound.Add(trigger.Parameters.FirstOrDefault(item => IsCancellationToken(item.Type)));
                continue;
            }
            var source = trigger.Parameters.FirstOrDefault(item => item.Name == parameter.Name &&
                SymbolEqualityComparer.IncludeNullability.Equals(item.Type, parameter.Type));
            if (source is null)
            {
                arguments = Array.Empty<IParameterSymbol?>();
                return false;
            }
            bound.Add(source);
        }
        arguments = bound;
        return true;
    }

    private static bool TryStateName(TypedConstant constant, INamedTypeSymbol stateType, out string name)
    {
        name = "";
        if (!SymbolEqualityComparer.Default.Equals(constant.Type, stateType) || constant.Value is null) return false;
        var field = stateType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(member =>
            member.HasConstantValue && Equals(member.ConstantValue, constant.Value));
        if (field is null) return false;
        name = field.Name;
        return true;
    }

    private static bool IsValueTask(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "ValueTask", Arity: 0 } named &&
        named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    private static bool IsTask(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "Task", Arity: 0 } named &&
        named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    private static bool IsValueTaskOfBoolean(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "ValueTask", Arity: 1 } named &&
        named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks" &&
        named.TypeArguments[0].SpecialType == SpecialType.System_Boolean;

    private static bool IsTaskOfBoolean(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "Task", Arity: 1 } named &&
        named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks" &&
        named.TypeArguments[0].SpecialType == SpecialType.System_Boolean;

    private static bool IsCancellationToken(ITypeSymbol type) => type.ToDisplayString() == CancellationTokenName;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private sealed class MachineModel(INamedTypeSymbol machine, INamedTypeSymbol stateType, string? initialState,
        IReadOnlyList<TriggerModel> triggers, bool metadata, bool validation, INamedTypeSymbol? triggerType,
        IReadOnlyList<RouteModel>? graph)
    {
        internal INamedTypeSymbol Machine { get; } = machine;
        internal INamedTypeSymbol StateType { get; } = stateType;
        internal INamedTypeSymbol? TriggerType { get; } = triggerType;
        internal string? InitialState { get; } = initialState;
        internal bool GenerateMetadata { get; } = metadata;
        internal bool GenerateValidation { get; } = validation;
        internal bool GenerateMoveTo { get; set; }
        internal ITypeSymbol? MoveContext { get; set; }
        internal IParameterSymbol? MoveCancellation { get; set; }
        internal (string Source, string Target, TriggerModel Trigger)[] Moves { get; set; } = [];
        internal string MoveName => IsAsync ? "MoveToAsync" : "MoveTo";
        internal bool IsGraph => graph is not null;
        internal IReadOnlyList<TriggerModel> Triggers { get; } = triggers;
        internal IEnumerable<RouteModel> Routes => graph ?? Triggers.SelectMany(trigger => trigger.Routes);
        internal bool IsAsync => Triggers.Any(trigger => trigger.IsAsync);
        internal string FireName => IsAsync ? "FireAsync" : "Fire";
    }

    private sealed class TriggerModel(IMethodSymbol method, string stem, IReadOnlyList<RouteModel> routes)
    {
        internal IMethodSymbol Method { get; } = method;
        internal string Stem { get; } = stem;
        internal bool IsAsync => !Method.ReturnsVoid;
        internal bool FilterDestination { get; set; }
        internal bool HasGuards => Routes.Any(route => route.Guard is not null);
        internal string TryName => "Try" + Stem + (IsAsync ? "Async" : "");
        internal string CanName => "Can" + Stem + (IsAsync ? "Async" : "");
        internal IReadOnlyList<RouteModel> Routes { get; } = routes;
    }

    private sealed class RouteModel
    {
        internal RouteModel(string source, string target, string? guardName, bool isFallback)
        {
            Source = source;
            Target = target;
            GuardName = guardName;
            IsFallback = isFallback;
        }

        internal string Source { get; }
        internal string Target { get; }
        internal string? When { get; set; }
        internal string? GuardName { get; }
        internal bool IsFallback { get; }
        internal CallbackModel? Guard { get; set; }
        internal CallbackModel? ExitAction { get; set; }
        internal CallbackModel? EntryAction { get; set; }
        internal CallbackModel? EntryFromAction { get; set; }
        internal bool HasHandler => ExitAction is not null || EntryAction is not null || EntryFromAction is not null;
        internal bool IsAsync => Guard?.IsAsync == true || ExitAction?.IsAsync == true ||
            EntryAction?.IsAsync == true || EntryFromAction?.IsAsync == true;
    }

    private sealed class CallbackModel(IMethodSymbol method, IReadOnlyList<IParameterSymbol?> arguments, bool isAsync)
    {
        internal IMethodSymbol Method { get; } = method;
        internal IReadOnlyList<IParameterSymbol?> Arguments { get; } = arguments;
        internal bool IsAsync { get; } = isAsync;
    }

    private enum LifecycleKind
    {
        Exit,
        Entry,
        EntryFrom,
    }

    private sealed class LifecycleDeclaration
    {
        internal LifecycleDeclaration(IMethodSymbol method, LifecycleKind kind, string state, string? triggerName)
        {
            Method = method;
            Kind = kind;
            State = state;
            TriggerName = triggerName;
        }

        internal IMethodSymbol Method { get; }
        internal LifecycleKind Kind { get; }
        internal string State { get; }
        internal string? TriggerName { get; }
        internal bool Matched { get; set; }
    }
}
