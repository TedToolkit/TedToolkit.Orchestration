using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.CodeAnalysis;

using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

using static TedToolkit.RoslynHelper.SourceComposer;
using static TedToolkit.RoslynHelper.SourceComposer<TedToolkit.Orchestration.StateMachine.Analyzer.StateMachineGenerator>;

namespace TedToolkit.Orchestration.StateMachine.Analyzer;

public sealed partial class StateMachineGenerator
{
    private sealed partial class Emitter(MachineModel model)
    {
        private readonly DataType? _command = model.TriggerType is null ? null : SymbolType(model.TriggerType);
        private readonly DataType _state = SymbolType(model.StateType);
        private readonly DataType _result = Runtime("TriggerResult").Generic(SymbolType(model.StateType));

        private static DataType Runtime(string name) =>
            new("global::TedToolkit.Orchestration.StateMachine".ToSimpleName().Sub(name));

        // RoslynHelper 2026.11.21 flattens nested types at the first generic argument.
        // Keep each constructed owner and its arguments separate, including inside arrays.
        private static DataType SymbolType(ITypeSymbol symbol)
        {
            DataType type;
            if (symbol is IArrayTypeSymbol array)
                type = DataType.ArrayOf(SymbolType(array.ElementType), array.Rank);
            else if (symbol is IDynamicTypeSymbol)
                type = new DataType("dynamic");
            else if (symbol is INamedTypeSymbol { IsTupleType: true } tuple)
            {
                var items = new TupleExpression();
                foreach (var item in tuple.TupleElements)
                    items.AddItem(SymbolType(item.Type), item.IsImplicitlyDeclared ? "" : item.Name);
                return new DataType(items);
            }
            else if (symbol is INamedTypeSymbol { IsGenericType: true } named)
            {
                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    return SymbolType(named.TypeArguments[0]).Null;
                var owner = named.ContainingType is null
                    ? new AliasExpression("global", named.ContainingNamespace.IsGlobalNamespace
                        ? Name(named.Name) : named.ContainingNamespace.FullName.ToSimpleName().Sub(Name(named.Name)))
                    : (IExpression)SymbolType(named.ContainingType).Type.Sub(Name(named.Name));
                type = new DataType(owner).Generic(named.TypeArguments.Select(SymbolType).ToArray());
            }
            else
                return DataType.FromSymbol(symbol);

            return symbol.NullableAnnotation == NullableAnnotation.Annotated ? type.Null : type;
        }

        private static SimpleNameExpression Name(string identifier) => identifier.ToValidIdentifier().ToSimpleName();
        private IExpression StateValue(string name) => _state.Type.Sub(Name(name));
        private static IExpression MethodName(IMethodSymbol method) => "nameof".ToSimpleName().Invoke(Name(method.Name));

        internal SourceFile Compose()
        {
            var file = File();
            file.DisableWarnings = false;
            file.NullableContext = NullableContextOptions.Enable;
            var machine = model.Machine;
            var declaration = Class(machine.Name).Partial;
            _ = machine.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public
                ? declaration.Public : declaration.Internal;
            if (model.IsGraph)
                declaration.IsStatic = true;
            else
            {
                declaration.Sealed.AddBaseType(Runtime("StateMachine").Generic(_state))
                    .AddMember(Constructor().Public
                        .AddParameter(Parameter(_state, "initialState"))
                        .AddInitializer(new ConstructorInitializer(isBase: true).AddArgument(Name("initialState"))));
                if (model.InitialState is { } initial)
                    declaration.AddMember(Constructor().Public
                        .AddInitializer(new ConstructorInitializer(isBase: false).AddArgument(StateValue(initial))));
            }
            if (model.GenerateValidation)
            {
                declaration.AddMember(CanTransition()).AddMember(EnsureTransition());
                if (_command is not null) declaration.AddMember(TryGetDestination()).AddMember(GetDestination());
            }
            if (_command is not null)
            {
                declaration.AddMember(Fire());
                declaration.AddMember(EnumDispatch(query: false));
                declaration.AddMember(EnumDispatch(query: true));
            }
            if (model.GenerateMoveTo)
                declaration.AddMember(MoveTo()).AddMember(MoveDispatch(query: false)).AddMember(MoveDispatch(query: true));
            if (model.GenerateMetadata) declaration.AddMember(Metadata());
            foreach (var trigger in model.Triggers)
            {
                declaration.AddMember(StrictTrigger(trigger));
                AddDispatch(declaration, trigger, query: false);
                AddDispatch(declaration, trigger, query: true);
            }

            if (machine.ContainingNamespace.IsGlobalNamespace)
                file.AddMember(declaration);
            else
                file.AddNameSpace(NameSpace(machine.ContainingNamespace.FullName).AddMember(declaration));
            return file;
        }

        private Property Metadata()
        {
            var routeType = model.IsGraph ? Runtime("TransitionEdge").Generic(_state)
                : _command is null ? Runtime("TransitionMetadata").Generic(_state)
                : Runtime("TransitionMetadata").Generic(_state, _command);
            var routes = new CollectionExpression();
            if (model.IsGraph)
                foreach (var edge in model.Routes)
                    routes.AddElement(routeType.New.AddArguments(StateValue(edge.Source), StateValue(edge.Target)));
            foreach (var trigger in model.Triggers)
            {
                var key = _command is null ? MethodName(trigger.Method) : CommandValue(trigger);
                foreach (var route in trigger.Routes)
                {
                    var item = routeType.New.AddArguments(
                        StateValue(route.Source), key, StateValue(route.Target),
                        route.Guard is null ? SimpleNameExpression.Null : MethodName(route.Guard.Method),
                        route.IsFallback.ToLiteral());
                    if (route.When is not null) item.AddVariable("When", CaseValue(trigger, route));
                    routes.AddElement(item);
                }
            }

            return Property(DataType.FromType(typeof(IReadOnlyList<>)).Generic(routeType), "Transitions")
                .Public.Static
                .AddRootDescription(new DescriptionSummary(
                    new DescriptionText("Gets all declared routes without executing a transition.")))
                .AddAccessor(new Accessor(AccessorType.GET))
                .AddDefault(DataType.FromType(typeof(Array)).Type.Sub("AsReadOnly").Generic(routeType).Invoke(routes));
        }

        private static Method TriggerMethod(TriggerModel trigger, string name, DataType returnType, bool partial)
        {
            var method = Method(name, ReturnType(returnType)).Public;
            method.IsAsync = trigger.IsAsync;
            method.IsPartial = partial;
            foreach (var symbol in trigger.Method.Parameters)
            {
                // The defining partial declaration already owns its attributes and optional defaults.
                var parameter = Parameter(symbol, SymbolType(symbol.Type));
                parameter.Attributes.Clear();
                if (partial) parameter.Default = null;
                method.AddParameter(parameter);
            }
            return method;
        }

        private static Method StrictTrigger(TriggerModel trigger)
        {
            var arguments = trigger.Method.Parameters.Select(parameter => Name(parameter.Name)).ToArray();
            var method = TriggerMethod(trigger, trigger.Method.Name,
                trigger.IsAsync ? DataType.ValueTask : DataType.Void, partial: true);
            return Strict(method, Name(trigger.TryName).Invoke(arguments), MethodName(trigger.Method));
        }

        private static Method Strict(Method method, IExpression attempt, IExpression triggerName)
        {
            var result = Name("__result");
            if (method.IsAsync) attempt = attempt.ConfigureAwait(false).Await();
            return method.AddStatement(new VariableExpression(DataType.Var, "__result").AddDefault(attempt))
                .AddStatement(result.Sub("Succeeded").Not.If.AddStatement(
                    Runtime("TriggerRejectedException").New.AddArguments(triggerName,
                        result.Sub("Source"), result.Sub("Rejection").SuppressNullableWarning().Sub("Value")).Throw));
        }

        private static IExpression CaseValue(TriggerModel trigger, RouteModel route) =>
            SymbolType(trigger.Method.Parameters[0].Type).Type.Sub(Name(route.When!));

        private void AddDispatch(TypeDeclaration declaration, TriggerModel trigger, bool query)
        {
            var result = query ? DataType.Bool : _result;
            var name = query ? trigger.CanName : trigger.TryName;
            var returnType = trigger.IsAsync ? DataType.ValueTaskOf(result) : result;
            var method = TriggerMethod(trigger, name, returnType, partial: false);
            declaration.AddMember(method);
            var filter = trigger.FilterDestination;
            if (filter)
            {
                // Both entry points select the route once, before any exit handler or state write.
                var call = Name("__" + name).Invoke(SimpleNameExpression.Null)
                    .AddArguments(trigger.Method.Parameters.Select(p => Name(p.Name)).ToArray());
                method.IsAsync = false;
                method.AddStatement(call.Return);
                method = TriggerMethod(trigger, "__" + name, returnType, partial: false).Private;
                method.Parameters.Insert(0, Parameter(SymbolType(model.StateType).Null, "__destination"));
                declaration.AddMember(method);
            }
            if (!query)
                method.AddStatement(Name("IsConsumerCallbackActive").If.AddStatement(
                    Runtime("ReentrantTriggerException").New.AddArguments(MethodName(trigger.Method), Name("State")).Throw));

            method.AddStatement(new VariableExpression(DataType.Var, "__source").AddDefault(Name("State")));
            if (trigger.HasGuards)
            {
                method.AddStatement(new VariableExpression(DataType.Var, "__matches").AddDefault(0.ToLiteral()));
                if (!query || filter)
                    method.AddStatement(new VariableExpression(DataType.Var, "__target").AddDefault(Name("__source")));
            }

            var dispatch = new SwitchStatement(Name("__source"));
            foreach (var group in trigger.Routes.GroupBy(route => route.Source, StringComparer.Ordinal))
            {
                var section = new SwitchSection().AddLabel(new SwitchLabel(StateValue(group.Key)));
                var candidates = group.Where(route => !route.IsFallback).ToArray();
                var fallback = group.SingleOrDefault(route => route.IsFallback);
                if (candidates[0].When is not null)
                {
                    var cases = new SwitchStatement(Name(trigger.Method.Parameters[0].Name));
                    foreach (var route in candidates)
                    {
                        var branch = new SwitchSection().AddLabel(new SwitchLabel(CaseValue(trigger, route)));
                        Accept(branch, route, query, filter);
                        cases.AddSection(branch);
                    }
                    section.AddStatement(cases);
                    Otherwise(section, fallback, query, filter);
                }
                else if (candidates[0].Guard is null)
                    Accept(section, candidates[0], query, filter);
                else
                    GuardedRoutes(section, trigger, candidates, fallback, query, filter);
                dispatch.AddSection(section);
            }

            dispatch.AddSection(new SwitchSection().AddLabel(new SwitchLabel())
                .AddStatement(query ? false.ToLiteral().Return : Rejected("NotPermitted")));
            method.AddStatement(dispatch);
        }

        private ReturnStatement Rejected(string reason) =>
            _result.Type.Sub("Rejected").Invoke(Name("__source"), Runtime("TriggerRejection").Type.Sub(reason)).Return;

        private void GuardedRoutes(SwitchSection section, TriggerModel trigger, RouteModel[] candidates,
            RouteModel? fallback, bool query, bool filter)
        {
            var matches = Name("__matches");
            foreach (var candidate in candidates)
            {
                var accepted = Callback(candidate.Guard!).If
                    .AddStatement(matches.PostIncrement());
                if (!query || filter) accepted.AddStatement(Name("__target").Assign(StateValue(candidate.Target)));
                section.AddStatement(Name("EnterConsumerCallback").Invoke().Using.AddStatement(accepted));
            }
            section.AddStatement(matches.GreaterThan(1.ToLiteral()).If.AddStatement(
                Runtime("AmbiguousTransitionException").New.AddArguments(MethodName(trigger.Method), Name("__source")).Throw));

            var selected = matches.EqualTo(1.ToLiteral()).If;
            Accept(selected, candidates[0], query, filter, candidates);
            section.AddStatement(selected);
            Otherwise(section, fallback, query, filter);
        }

        private void Otherwise(IStatementOwner body, RouteModel? fallback, bool query, bool filter)
        {
            if (fallback is null) body.AddStatement(query ? false.ToLiteral().Return : Rejected("GuardRejected"));
            else Accept(body, fallback, query, filter);
        }

        private void Accept(IStatementOwner body, RouteModel route, bool query, bool filter, RouteModel[]? candidates = null)
        {
            var source = Name("__source");
            var target = candidates is null ? StateValue(route.Target) : Name("__target");
            if (filter)
            {
                var requested = Name("__destination");
                var mismatch = requested.Sub("HasValue").And(requested.NotEqualTo(target));
                body.AddStatement(mismatch.If.AddStatement(query ? false.ToLiteral().Return : Rejected("GuardRejected")));
            }
            if (query)
            {
                body.AddStatement(true.ToLiteral().Return);
                return;
            }

            AddAction(body, route.ExitAction);
            body.AddStatement(Name("State").Assign(target));
            body.AddStatement(Name("RaiseTransitioned").Invoke(source, target));
            if (candidates is null)
            {
                AddAction(body, route.EntryAction);
                AddAction(body, route.EntryFromAction);
            }
            else
            {
                foreach (var entry in candidates.GroupBy(item => item.Target, StringComparer.Ordinal).Select(g => g.First()))
                {
                    if (entry.EntryAction is null && entry.EntryFromAction is null) continue;
                    var onEntry = target.EqualTo(StateValue(entry.Target)).If;
                    AddAction(onEntry, entry.EntryAction);
                    AddAction(onEntry, entry.EntryFromAction);
                    body.AddStatement(onEntry);
                }
            }
            body.AddStatement(Name("RaiseTransitionCompleted").Invoke(source, target));
            body.AddStatement(_result.Type.Sub("Success").Invoke(source, target).Return);
        }

        private static IExpression Callback(CallbackModel callback)
        {
            var call = Name(callback.Method.Name).Invoke(callback.Arguments.Select(parameter =>
                parameter is null ? SimpleNameExpression.Default : Name(parameter.Name)).ToArray());
            return callback.IsAsync ? call.ConfigureAwait(false).Await() : call;
        }

        private static void AddAction(IStatementOwner body, CallbackModel? action)
        {
            if (action is null) return;
            body.AddStatement(Name("EnterConsumerCallback").Invoke().Using.AddStatement(Callback(action)));
        }
    }
}
