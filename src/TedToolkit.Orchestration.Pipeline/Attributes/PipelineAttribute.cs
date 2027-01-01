namespace TedToolkit.Orchestration.Pipeline.Attributes;

/// <summary>Generates an executor with Execute or ExecuteAsync for a root step or composite.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PipelineAttribute : Attribute
{
    /// <summary>Gets or sets the generated type-name stem. The generator appends <c>Pipeline</c>.</summary>
    public string? Name { get; set; }
}
