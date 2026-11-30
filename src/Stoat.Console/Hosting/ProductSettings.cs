using Microsoft.Extensions.Configuration;

namespace Stoat.Console.Hosting;

/// <summary>
/// critterstack's settings and the names an earlier Stoat read. The <c>CritterStack</c> configuration section
/// (<c>CritterStack__X</c> in the environment) and the <c>CRITTERSTACK_*</c> variables are the names; the <c>Stoat</c>
/// section and the <c>STOAT_*</c> variables keep working, and where both are set the new name wins.
/// </summary>
/// <remarks>
/// The code reads every setting under its earlier key (<c>Stoat:DataPath</c>), so one configuration source makes both
/// names work everywhere: <see cref="AddCritterStackSettings"/> answers a <c>Stoat:</c> key with the
/// <c>CritterStack:</c> value whenever one is set. It is added last, after the environment and the command line, which is
/// what lets the new name win.
/// </remarks>
public static class ProductSettings
{
    public const string Section = "CritterStack";
    public const string EarlierSection = "Stoat";
    public const string VariablePrefix = "CRITTERSTACK_";
    public const string EarlierVariablePrefix = "STOAT_";

    /// <summary>Make every <c>CritterStack:</c> setting answer for its <c>Stoat:</c> key, winning over it.</summary>
    public static ConfigurationManager AddCritterStackSettings(this ConfigurationManager configuration)
    {
        ((IConfigurationBuilder)configuration).Add(new CritterStackSettingsSource(configuration));
        return configuration;
    }

    /// <summary>
    /// An environment variable by its <c>CRITTERSTACK_</c> name, falling back to the <c>STOAT_</c> name an earlier Stoat
    /// read: <c>Variable(environment, "CRITTERSTACK_URL")</c> reads <c>CRITTERSTACK_URL</c>, else <c>STOAT_URL</c>.
    /// </summary>
    public static string? Variable(Func<string, string?> environment, string name)
    {
        if (nonEmpty(environment(name)) is { } value) return value;
        return name.StartsWith(VariablePrefix, StringComparison.Ordinal)
            ? nonEmpty(environment(EarlierVariablePrefix + name[VariablePrefix.Length..]))
            : null;
    }

    /// <summary>The earlier variable a <c>CRITTERSTACK_</c> name stands in for, for messages that name both.</summary>
    public static string EarlierVariable(string name)
        => name.StartsWith(VariablePrefix, StringComparison.Ordinal) ? EarlierVariablePrefix + name[VariablePrefix.Length..] : name;

    private static string? nonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed class CritterStackSettingsSource(IConfiguration root) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new CritterStackSettingsProvider(root);
    }

    // Reads the whole configuration it sits in, so a CritterStack: value from any source answers. It never answers a
    // CritterStack: key itself, so reading the root from inside it cannot come back here.
    private sealed class CritterStackSettingsProvider(IConfiguration root) : ConfigurationProvider
    {
        private const string earlierPrefix = EarlierSection + ":";

        public override bool TryGet(string key, out string? value)
        {
            value = null;
            if (!key.StartsWith(earlierPrefix, StringComparison.OrdinalIgnoreCase)) return false;

            value = root[Section + ":" + key[earlierPrefix.Length..]];
            return value is not null;
        }

        public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
        {
            var keys = earlierKeys.ToList();
            if (parentPath is null)
            {
                if (root.GetSection(Section).GetChildren().Any()) keys.Add(EarlierSection);
            }
            else if (parentPath.Equals(EarlierSection, StringComparison.OrdinalIgnoreCase)
                     || parentPath.StartsWith(earlierPrefix, StringComparison.OrdinalIgnoreCase))
            {
                keys.AddRange(root.GetSection(Section + parentPath[EarlierSection.Length..]).GetChildren().Select(x => x.Key));
            }

            keys.Sort(ConfigurationKeyComparer.Instance.Compare);
            return keys;
        }
    }
}
