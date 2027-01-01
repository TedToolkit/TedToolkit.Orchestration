using System;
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
        private IExpression CommandValue(string name) => _command!.Type.Sub(Name(name));

        private Method CanTransition()
        {
            var source = Name("source");
            var destination = Name("destination");
            var dispatch = new SwitchStatement(source);
            foreach (var group in model.Routes.GroupBy(route => route.Source, StringComparer.Ordinal))
            {
                var allowed = group.Select(route => route.Target).Distinct(StringComparer.Ordinal)
                    .Select(target => (IExpression)destination.EqualTo(StateValue(target)))
                    .Aggregate((left, right) => left.Or(right));
                dispatch.AddSection(new SwitchSection().AddLabel(new SwitchLabel(StateValue(group.Key)))
                    .AddStatement(allowed.Return));
            }

            return Method("CanTransition", ReturnType(DataType.Bool)).Public.Static
                .AddRootDescription(Summary("Checks whether a direct edge connects the two states, regardless of command."))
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
                .AddRootDescription(Summary("Throws InvalidOperationException if no direct edge connects the two states."))
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_state, "destination"))
                .AddStatement(allowed.Not.If.AddStatement(DataType.FromType(typeof(InvalidOperationException))
                    .New.AddArguments(message).Throw));
        }

        private Method TryGetDestination()
        {
            var destination = Name("destination");
            var dispatch = new SwitchStatement(Name("trigger"));
            foreach (var command in model.Routes.GroupBy(route => route.Command!, StringComparer.Ordinal))
            {
                var section = new SwitchSection().AddLabel(new SwitchLabel(CommandValue(command.Key)));
                foreach (var group in command.GroupBy(route => route.Target, StringComparer.Ordinal))
                {
                    var match = group.Select(route => (IExpression)Name("source").EqualTo(StateValue(route.Source)))
                        .Aggregate((left, right) => left.Or(right));
                    section.AddStatement(match.If
                        .AddStatement(destination.Assign(StateValue(group.Key)))
                        .AddStatement(true.ToLiteral().Return));
                }
                dispatch.AddSection(section.AddStatement(false.ToLiteral().Return));
            }

            return Method("TryGetDestination", ReturnType(DataType.Bool)).Public.Static
                .AddRootDescription(Summary("Looks up a command without executing it. Returns false and sets destination to its default value if no route matches."))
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
                .AddRootDescription(Summary("Returns the destination without executing the command. Throws TriggerRejectedException if no route matches."))
                .AddParameter(Parameter(_state, "source"))
                .AddParameter(Parameter(_command!, "trigger"))
                .AddStatement(lookup.If.AddStatement(Name("destination").Return))
                .AddStatement(Runtime("TriggerRejectedException").New.AddArguments(
                    trigger.Sub("ToString").Invoke(), source, Runtime("TriggerRejection").Type.Sub("NotPermitted")).Throw);
        }

        private Method Fire()
        {
            var trigger = Name("trigger");
            var method = Method(model.FireName, ReturnType(model.IsAsync ? DataType.ValueTask : DataType.Void))
                .Public.AddParameter(Parameter(_command!, "trigger"))
                .AddRootDescription(Summary("Executes the command or throws TriggerRejectedException if it is rejected."));
            method.IsAsync = model.IsAsync;
            return Strict(method, Name("Try" + model.FireName).Invoke(trigger), trigger.Sub("ToString").Invoke());
        }

        private Method EnumDispatch(bool query)
        {
            var result = query ? DataType.Bool : _result;
            var method = Method((query ? "Can" : "Try") + model.FireName,
                    ReturnType(model.IsAsync ? DataType.ValueTaskOf(result) : result))
                .Public.AddParameter(Parameter(_command!, "trigger"))
                .AddRootDescription(DispatchSummary(query));
            method.IsAsync = model.IsAsync;
            var dispatch = new SwitchStatement(Name("trigger"));
            foreach (var trigger in model.Triggers)
            {
                IExpression call = Name(query ? trigger.CanName : trigger.TryName).Invoke();
                if (trigger.IsAsync) call = call.ConfigureAwait(false).Await();
                dispatch.AddSection(new SwitchSection().AddLabel(new SwitchLabel(CommandValue(trigger.Stem)))
                    .AddStatement(call.Return));
            }

            return method.AddStatement(dispatch).AddStatement(query
                ? false.ToLiteral().Return
                : _result.Type.Sub("Rejected").Invoke(Name("State"), Runtime("TriggerRejection").Type.Sub("NotPermitted")).Return);
        }
    }
}
