using CritterStack.Coordination.Plans;
using CritterStack.Persistence;

namespace CritterStack.Hosting;

/// <summary>
/// critterstack's per-user folder, <c>~/.critterstack</c>: the coordination store, repository icons and
/// the exports of purged plans. Every default path that lives in it is built here, so the folder is named in one place.
/// <c>CritterStack:Home</c> moves the whole folder; each path still has its own setting (<c>CritterStack:DataPath</c>,
/// <c>CritterStack:IconsPath</c>, <c>CritterStack:PurgedPath</c>).
/// </summary>
public static class CritterStackHome
{
    public const string FolderName = ".critterstack";

    /// <summary>The folder itself, when it is not <c>~/.critterstack</c>.</summary>
    public const string HomeKey = "CritterStack:Home";

    public static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The home folder: <c>CritterStack:Home</c>, else <c>.critterstack</c> under the user's home.</summary>
    public static string Folder(IConfiguration? configuration = null, string? userHome = null)
        => configuration?[HomeKey] is { Length: > 0 } configured
            ? configured
            : Path.Combine(userHome ?? UserHome, FolderName);

    /// <summary>A default path inside the home folder: <c>coordination</c>, <c>icons</c> or <c>purged</c>.</summary>
    public static string PathTo(IConfiguration? configuration, string child) => Path.Combine(Folder(configuration), child);

    /// <summary>
    /// Whether anything at all would be read from or written to the home folder: some path left to its default. A host
    /// with every path set (the spec hosts, the codegen run) never looks at the user's home.
    /// </summary>
    public static bool AnythingDefaultsHere(IConfiguration configuration, Func<string, string?> environment)
    {
        var store = configuration[CritterStackStorage.ConnectionStringKey] is not { Length: > 0 }
                    && configuration[CritterStackStorage.DataPathKey] is not { Length: > 0 };
        var icons = configuration[Coordination.Repositories.RepositoryIconStore.IconsPathKey] is not { Length: > 0 };
        var purged = configuration[PlanPurger.PurgedPathKey] is not { Length: > 0 };
        return store || icons || purged;
    }

    /// <summary>Whether this start uses the data folder at all: the server, and <c>db-compact</c>. A command such as
    /// <c>codegen</c> or <c>describe</c> builds the host but reads no data, so it never migrates a store
    /// (<see cref="CritterStack.Persistence.EarlierStoreMigration"/>).</summary>
    public static bool StartUsesData(string[] args)
        => args is [] or ["run", ..] or ["db-compact", ..] || (args.Length > 0 && args[0].StartsWith('-'));
}
