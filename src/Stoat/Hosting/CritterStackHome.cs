using Stoat.Console.Hosting;
using Stoat.Coordination.Plans;
using Stoat.Persistence;

namespace Stoat.Hosting;

/// <summary>What starting critterstack did about the folder an earlier Stoat kept its data in.</summary>
public enum HomeMoveOutcome
{
    /// <summary>Nothing to do: no earlier folder, or nothing here defaults into the home folder.</summary>
    NotNeeded,

    /// <summary>The earlier folder became the home folder, and the message says so (once: the earlier folder is gone).</summary>
    Moved,

    /// <summary>Both folders exist: the home folder is used and the earlier one is left alone, said on every start.</summary>
    BothExist,

    /// <summary>The earlier folder could not be moved, or a server still uses it. Nothing moved; the message says what to do.</summary>
    Failed,
}

public record HomeMove(HomeMoveOutcome Outcome, string Folder, string? Message);

/// <summary>
/// critterstack's per-user folder, <c>~/.critterstack</c>: the coordination store, the plans directory, repository icons and
/// the exports of purged plans. Every default path that lives in it is built here, so the folder is named in one place.
/// <c>CritterStack:Home</c> moves the whole folder; each path still has its own setting (<c>Stoat:DataPath</c>,
/// <c>Stoat:PlansPath</c>, <c>Stoat:IconsPath</c>, <c>Stoat:PurgedPath</c>).
/// </summary>
/// <remarks>
/// An earlier Stoat kept the same data in <c>~/.stoat</c>. The first start that finds <c>~/.stoat</c> and no
/// <c>~/.critterstack</c> moves it, whole, and says so (<see cref="MoveEarlierFolder"/>). The move is one rename, so a
/// failure leaves the earlier folder exactly as it was; critterstack then does not start, rather than begin an empty
/// store beside the person's data, and says how to move it by hand.
/// </remarks>
public static class CritterStackHome
{
    public const string FolderName = ".critterstack";
    public const string EarlierFolderName = ".stoat";

    /// <summary>The folder itself, when it is not <c>~/.critterstack</c>. Set, nothing is ever moved into it.</summary>
    public const string HomeKey = "CritterStack:Home";

    /// <summary>Where an earlier Stoat listened by default: a server answering there is still using the earlier folder.</summary>
    public const string EarlierServerUrl = "http://localhost:5526";

    public static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The home folder: <c>CritterStack:Home</c>, else <c>.critterstack</c> under the user's home.</summary>
    public static string Folder(IConfiguration? configuration = null, string? userHome = null)
        => configuration?[HomeKey] is { Length: > 0 } configured
            ? configured
            : Path.Combine(userHome ?? UserHome, FolderName);

    /// <summary>A default path inside the home folder: <c>coordination</c>, <c>plans</c>, <c>icons</c> or <c>purged</c>.</summary>
    public static string PathTo(IConfiguration? configuration, string child) => Path.Combine(Folder(configuration), child);

    public static string EarlierFolder(string userHome) => Path.Combine(userHome, EarlierFolderName);

    /// <summary>
    /// Whether anything at all would be read from or written to the home folder: some path left to its default. A host
    /// with every path set (the spec hosts, the codegen run) never looks at the user's home.
    /// </summary>
    public static bool AnythingDefaultsHere(IConfiguration configuration, Func<string, string?> environment)
    {
        var store = configuration[StoatStorage.ConnectionStringKey] is not { Length: > 0 }
                    && configuration[StoatStorage.DataPathKey] is not { Length: > 0 };
        var plans = configuration[PlanImporter.PlansPathKey] is not { Length: > 0 }
                    && ProductSettings.Variable(environment, PlanImporter.PlansPathVariable) is null;
        var icons = configuration[Coordination.Repositories.RepositoryIconStore.IconsPathKey] is not { Length: > 0 };
        var purged = configuration[PlanPurger.PurgedPathKey] is not { Length: > 0 };
        return store || plans || icons || purged;
    }

    /// <summary>
    /// The one-time move of <c>~/.stoat</c> to <c>~/.critterstack</c>. Only for a start that uses the folder: with
    /// <c>CritterStack:Home</c> set, or every path set, it touches nothing.
    /// </summary>
    /// <param name="userHome">The user's home folder. Injected: tests pass a temporary one, never the real one.</param>
    /// <param name="earlierServerAnswers">Whether a Stoat server still answers, and so still has the earlier folder open.</param>
    /// <param name="move">The rename; <see cref="Directory.Move"/> unless a test says otherwise.</param>
    public static HomeMove MoveEarlierFolder(
        IConfiguration configuration,
        string userHome,
        Func<string, string?> environment,
        Func<bool> earlierServerAnswers,
        Action<string, string>? move = null)
    {
        var home = Folder(configuration, userHome);
        if (configuration[HomeKey] is { Length: > 0 } || !AnythingDefaultsHere(configuration, environment))
        {
            return new HomeMove(HomeMoveOutcome.NotNeeded, home, null);
        }

        var earlier = EarlierFolder(userHome);
        if (!Directory.Exists(earlier)) return new HomeMove(HomeMoveOutcome.NotNeeded, home, null);

        if (Directory.Exists(home) || File.Exists(home))
        {
            return new HomeMove(HomeMoveOutcome.BothExist, home,
                $"critterstack uses {home}. {earlier} was left alone: critterstack does not read it, and it can be deleted once nothing else uses it.");
        }

        if (earlierServerAnswers())
        {
            return new HomeMove(HomeMoveOutcome.Failed, home,
                $"{earlier} was not moved to {home}: a Stoat server is answering at {EarlierServerUrl} and still uses it. "
                + "Stop that server, then start critterstack again and it moves the folder. Nothing was changed.");
        }

        try
        {
            (move ?? Directory.Move)(earlier, home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new HomeMove(HomeMoveOutcome.Failed, home,
                $"{earlier} could not be moved to {home} ({e.Message}). It was left exactly as it was, and critterstack did not start. "
                + $"Move it by hand ({MoveByHand(earlier, home)}) and start critterstack again, "
                + $"or set {HomeKey} (CritterStack__Home) to {earlier} to keep the data where it is.");
        }

        return new HomeMove(HomeMoveOutcome.Moved, home,
            $"Moved {earlier} to {home}: critterstack keeps its store, plans, repository icons and purged plans there now. "
            + "This is said once; the earlier folder no longer exists.");
    }

    /// <summary>The command a person runs to make the move themselves.</summary>
    public static string MoveByHand(string earlier, string home)
        => OperatingSystem.IsWindows() ? $"move \"{earlier}\" \"{home}\"" : $"mv \"{earlier}\" \"{home}\"";

    /// <summary>Whether this start uses the data folder at all: the server, and <c>db-compact</c>. A command such as
    /// <c>codegen</c> or <c>describe</c> builds the host but reads no data, so it never moves anything.</summary>
    public static bool StartUsesData(string[] args)
        => args is [] or ["run", ..] or ["db-compact", ..] || (args.Length > 0 && args[0].StartsWith('-'));

    /// <summary>Asks the earlier server's default address once, briefly. Unreachable is "no".</summary>
    public static bool EarlierServerAnswers()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var response = http.GetAsync(EarlierServerUrl + "/api/about").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
