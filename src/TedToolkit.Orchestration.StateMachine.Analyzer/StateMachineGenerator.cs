using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using TedToolkit.RoslynHelper;

namespace TedToolkit.Orchestration.StateMachine.Analyzer;

/// <summary>Generates state storage inheritance and direct implementations for partial trigger methods.</summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class StateMachineGenerator : IIncrementalGenerator
{
    private const string RuntimeNamespace = "TedToolkit.Orchestration.StateMachine";
    internal const string MachineAttributeName = RuntimeNamespace + ".StateMachineAttribute`1";
    internal const string TypedAttributeName = RuntimeNamespace + ".StateMachineAttribute`2";
    private const string GraphAttributeName = RuntimeNamespace + ".TransitionGraphAttribute`1";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        Register(context, MachineAttributeName);
        Register(context, TypedAttributeName);
        Register(context, GraphAttributeName);
    }

    private static void Register(IncrementalGeneratorInitializationContext context, string attributeName)
    {
        var machines = context.SyntaxProvider.ForAttributeWithMetadataName(
            attributeName,
            static (node, _) => node is ClassDeclarationSyntax,
            static (syntax, _) => ((INamedTypeSymbol)syntax.TargetSymbol, syntax.Attributes[0]));
        context.RegisterSourceOutput(machines, static (output, item) => Generate(output, item.Item1, item.Item2));
    }

    private static bool IsMachineAttribute(AttributeData attribute) =>
        attribute.AttributeClass is { MetadataName: "StateMachineAttribute`1" or "StateMachineAttribute`2" or "TransitionGraphAttribute`1" } type
        && type.ContainingNamespace.ToDisplayString() == RuntimeNamespace;

    private static void Generate(SourceProductionContext context, INamedTypeSymbol machine, AttributeData attribute)
    {
        // A malformed declaration with multiple attributes must only produce one diagnostic.
        var declarations = machine.GetAttributes().Where(IsMachineAttribute).ToArray();
        if (declarations.Length == 0 ||
            declarations[0].ApplicationSyntaxReference?.SyntaxTree != attribute.ApplicationSyntaxReference?.SyntaxTree ||
            declarations[0].ApplicationSyntaxReference?.Span != attribute.ApplicationSyntaxReference?.Span) return;
        var location = machine.Locations.FirstOrDefault(item => item.IsInSource) ?? Location.None;
        if (!TryCreateModel(machine, declarations, out var model, out var error))
        {
            context.ReportDiagnostic(Diagnostic.Create(StateMachineDiagnostics.InvalidDeclaration, location, error));
            return;
        }

        new Emitter(model!).Compose().Generate(context, machine.FullName.ToHintNameKeepDot() + ".StateMachine");
    }
}