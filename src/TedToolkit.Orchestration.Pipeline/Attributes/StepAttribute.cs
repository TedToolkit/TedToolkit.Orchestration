namespace TedToolkit.Orchestration.Pipeline.Attributes;

/// <summary>Makes a static method available as a step in a graph. The executor supplies its cancellation token.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class StepAttribute : Attribute;
