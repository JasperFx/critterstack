namespace CritterStack.Hosting;

/// <summary>
/// critterstack's names for its settings: the <c>CritterStack</c> configuration section (<c>CritterStack__X</c> in the
/// environment) and the <c>CRITTERSTACK_*</c> variables.
/// </summary>
public static class ProductSettings
{
    public const string Section = "CritterStack";
    public const string VariablePrefix = "CRITTERSTACK_";

    /// <summary>An environment variable, or null when it is unset or blank.</summary>
    public static string? Variable(Func<string, string?> environment, string name)
        => environment(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}
