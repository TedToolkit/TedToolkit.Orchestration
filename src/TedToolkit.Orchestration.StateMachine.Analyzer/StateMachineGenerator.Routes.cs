using System;
using System.Collections.Generic;
using System.Linq;

using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

using static TedToolkit.RoslynHelper.SourceComposer;
using static TedToolkit.RoslynHelper.SourceComposer<TedToolkit.Orchestration.StateMachine.Analyzer.StateMachineGenerator>;

namespace TedToolkit.Orchestration.StateMachine.Analyzer;

public sealed partial class StateMachineGenerator
{
    private sealed partial class Emitter
    {
        private IExpression CommandValue(TriggerModel trigger) => _command!.Type.Sub(Name(trigger.Stem));

        private IExpression Matches(IExpression state, IEnumerable<string> names) =>
            names.Distinct(StringComparer.Ordinal).Select(name => (IExpression)state.EqualTo(StateValue(name)))
                .Aggregate((left, right) => left.Or(right));

        private Method CanTransition()
        {
            var source = Name("source");
            var destination = Name("destination");
            var dispatch = new SwitchStatement(source);
            foreach (var group in model.Routes.GroupBy(route => route.Source, StringComparer.Ordinal))
            {
                var allowed = Matches(destination, group.Select(route => route.Target));
                dispatch.AddSection(new SwitchSection().AddLabel(new SwitchLabel(StateValue(group.Key)))
                    .AddStatement(allowed.Return));
            }

            return Method("CanTransition", ReturnType(DataType.Bool)).Public.Static
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_state, "destination"))
                .AddStatement(dispatch)
                .AddStatement(false.ToLiteral().Return);
        }

        private Method EnsureTransition()
        {
            var allowed = Name("CanTransition").Invoke(Name("source"), Name("destination"));
            var message = DataType.String.Type.Sub("Format").Invoke(
                "No transition from {0} to {1} is declared.".ToLiteral(), Name("source"), Name("destination"));
            return Method("EnsureTransition", ReturnType(DataType.Void)).Public.Static
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_state, "destination"))
                .AddStatement(allowed.Not.If.AddStatement(DataType.FromType(typeof(InvalidOperationException))
                    .New.AddArguments(message).Throw));
        }

        private Method TryGetDestination()
        {
            var destination = Name("destination");
            var dispatch = new SwitchStatement(Name("trigger"));
            foreach (var trigger in model.Triggers)
            {
                var section = new SwitchSection().AddLabel(new SwitchLabel(CommandValue(trigger)));
                foreach (var group in trigger.Routes.GroupBy(route => route.Target, StringComparer.Ordinal))
                {
                    var match = Matches(Name("source"), group.Select(route => route.Source));
                    section.AddStatement(match.If
                        .AddStatement(destination.Assign(StateValue(group.Key)))
                        .AddStatement(true.ToLiteral().Return));
                }
                dispatch.AddSection(section.AddStatement(false.ToLiteral().Return));
            }

            return Method("TryGetDestination", ReturnType(DataType.Bool)).Public.Static
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_command!, "trigger"))
                .AddParameter(Parameter(SymbolType(model.StateType).Out, "destination"))
                .AddStatement(destination.Assign(SimpleNameExpression.Default))
                .AddStatement(dispatch)
                .AddStatement(false.ToLiteral().Return);
        }

        private Method GetDestination()
        {
            var trigger = Name("trigger");
            var source = Name("source");
            var lookup = Name("TryGetDestination").Invoke(source, trigger)
                .AddArgument(new Argument(new VariableExpression(DataType.Var, "destination")).Out);
            return Method("GetDestination", ReturnType(_state)).Public.Static
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_command!, "trigger"))
                .AddStatement(lookup.If.AddStatement(Name("destination").Return))
                .AddStatement(Runtime("TriggerRejectedException").New.AddArguments(
                    trigger.Sub("ToString").Invoke(), source, Runtime("TriggerRejection").Type.Sub("NotPermitted")).Throw);
        }

        private Method MoveMethod(string name, DataType result)
        {
            var method = Method(name, ReturnType(result)).Public.AddParameter(Parameter(_state, "destination"));
            method.IsAsync = model.IsAsync;
            if (model.MoveContext is { } context)
                method.AddParameter(Parameter(SymbolType(context), "context"));
            if (model.MoveCancellation is { } token)
            {
                var parameter = Parameter(SymbolType(token.Type), "cancellationToken");
                if (token.HasExplicitDefaultValue) parameter.Default = SimpleNameExpression.Default;
                method.AddParameter(parameter);
            }
            return method;
        }

        private Method MoveTo()
        {
            var method = MoveMethod(model.MoveName, model.IsAsync ? DataType.ValueTask : DataType.Void);
            var attempt = Name("Try" + model.MoveName).Invoke(Name("destination"));
            if (model.MoveContext is not null) attempt.AddArgument(Name("context"));
            if (model.MoveCancellation is not null) attempt.AddArgument(Name("cancellationToken"));
            return Strict(method, attempt, model.MoveName.ToLiteral());
        }

        private Method MoveDispatch(bool query)
        {
            var result = query ? DataType.Bool : _result;
            var method = MoveMethod((query ? "Can" : "Try") + model.MoveName,
                model.IsAsync ? DataType.ValueTaskOf(result) : result);
            if (!query)
                method.AddStatement(Name("IsConsumerCallbackActive").If.AddStatement(
                    Runtime("ReentrantTriggerException").New.AddArguments(model.MoveName.ToLiteral(), Name("State")).Throw));

            var dispatch = new SwitchStatement(Name("destination"));
            foreach (var group in model.Moves.GroupBy(edge => edge.Target))
            {
                var section = new SwitchSection().AddLabel(new SwitchLabel(StateValue(group.Key)));
                var choices = group.GroupBy(edge => edge.Trigger).ToArray();
                // A single-target trigger already rejects invalid sources in its own dispatch.
                if (choices.Length == 1 && choices[0].Key.Routes.All(route => route.Target == group.Key))
                    section.AddStatement(ForwardMove(choices[0].Key, query));
                else
                {
                    foreach (var routes in choices)
                    {
                        var permitted = Matches(Name("State"), routes.Select(edge => edge.Source));
                        section.AddStatement(permitted.If.AddStatement(ForwardMove(routes.Key, query)));
                    }
                    section.AddStatement(NotPermitted(query));
                }
                dispatch.AddSection(section);
            }
            return method.AddStatement(dispatch).AddStatement(NotPermitted(query));
        }

        private static ReturnStatement ForwardMove(TriggerModel trigger, bool query)
        {
            var name = query ? trigger.CanName : trigger.TryName;
            var call = trigger.FilterDestination
                ? Name("__" + name).Invoke(Name("destination")) : Name(name).Invoke();
            foreach (var parameter in trigger.Method.Parameters)
                call.AddArgument(Name(IsCancellationToken(parameter.Type) ? "cancellationToken" : "context"));
            return Forward(trigger, call);
        }

        private static ReturnStatement Forward(TriggerModel trigger, IExpression call)
        {
            if (trigger.IsAsync) call = call.ConfigureAwait(false).Await();
            return call.Return;
        }

        private ReturnStatement NotPermitted(bool query) => query
            ? false.ToLiteral().Return
            : _result.Type.Sub("Rejected").Invoke(Name("State"), Runtime("TriggerRejection").Type.Sub("NotPermitted")).Return;

        private Method Fire()
        {
            var trigger = Name("trigger");
            var method = Method(model.FireName, ReturnType(model.IsAsync ? DataType.ValueTask : DataType.Void))
                .Public.AddParameter(Parameter(_command!, "trigger"));
            method.IsAsync = model.IsAsync;
            return Strict(method, Name("Try" + model.FireName).Invoke(trigger), trigger.Sub("ToString").Invoke());
        }

        private Method EnumDispatch(bool query)
        {
            var result = query ? DataType.Bool : _result;
            var method = Method((query ? "Can" : "Try") + model.FireName,
                    ReturnType(model.IsAsync ? DataType.ValueTaskOf(result) : result))
                .Public.AddParameter(Parameter(_command!, "trigger"));
            method.IsAsync = model.IsAsync;
            var dispatch = new SwitchStatement(Name("trigger"));
            foreach (var trigger in model.Triggers)
            {
                var call = Name(query ? trigger.CanName : trigger.TryName).Invoke();
                dispatch.AddSection(new SwitchSection().AddLabel(new SwitchLabel(CommandValue(trigger)))
                    .AddStatement(Forward(trigger, call)));
            }

            return method.AddStatement(dispatch).AddStatement(NotPermitted(query));
        }
    }
}
