using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Hosting;
using CritterStack.Persistence;

namespace CritterStack.Tests;

/// <summary>
/// critterstack's folder is <c>~/.critterstack</c>, and every default path is inside it. Every test here runs against a
/// temporary home folder it creates: none reads or writes anything in the real one.
/// </summary>
public class CritterStackHomeTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("critterstack-home-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
    }

    private static IConfiguration configuration(params (string Key, string Value)[] settings)
        => new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    private static readonly Func<string, string?> nothingSet = _ => null;

    private string home => Path.Combine(_home, ".critterstack");

    [Fact]
    public void a_start_with_every_path_set_never_looks_at_the_home_folder()
    {
        CritterStackHome.AnythingDefaultsHere(configuration(
            (CritterStackStorage.DataPathKey, "/elsewhere/data"),
            (RepositoryIconStore.IconsPathKey, "/elsewhere/icons"),
            (PlanPurger.PurgedPathKey, "/elsewhere/purged")), nothingSet).ShouldBeFalse();

        CritterStackHome.AnythingDefaultsHere(configuration(
            (RepositoryIconStore.IconsPathKey, "/elsewhere/icons"),
            (PlanPurger.PurgedPathKey, "/elsewhere/purged")), nothingSet).ShouldBeTrue();
    }

    [Fact]
    public void every_default_path_is_inside_the_one_home_folder()
    {
        var chosen = Path.Combine(_home, "chosen");
        var settings = configuration((CritterStackHome.HomeKey, chosen));

        CritterStackHome.Folder(configuration(), _home).ShouldBe(home);
        CritterStackStorage.ResolveConnectionString(settings)
            .ShouldBe($"Data Source={Path.Combine(chosen, "coordination", CritterStackStorage.DatabaseFileName)}");
        new RepositoryIconStore(settings).ShouldNotBeNull();
        CritterStackHome.PathTo(settings, "icons").ShouldBe(Path.Combine(chosen, "icons"));
        CritterStackHome.PathTo(settings, "purged").ShouldBe(Path.Combine(chosen, "purged"));
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "run" }, true)]
    [InlineData(new[] { "db-compact" }, true)]
    [InlineData(new[] { "--environment", "Development" }, true)]
    [InlineData(new[] { "codegen", "write" }, false)]
    [InlineData(new[] { "describe" }, false)]
    public void only_a_start_that_uses_the_data_migrates_it(string[] args, bool uses)
        => CritterStackHome.StartUsesData(args).ShouldBe(uses);
}
