using System.Collections;
using Shouldly;
using Stoat.Coordination.Repositories;

namespace Stoat.Tests;

/// <summary>
/// The handler folds a command's events onto <see cref="RepositoryRecord.Clone"/> and answers with that, so a property the clone
/// leaves out reads as its default in every command's answer while the stream says otherwise: a repository with CI off answered
/// "CI on" after any change to it, until 2026-11-12.
/// </summary>
public class RepositoryCloneTests
{
    [Fact]
    public void a_clone_never_drops_a_property_of_the_repository()
    {
        var at = new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
        var original = new RepositoryRecord
        {
            Id = "repo/JasperFx/stoat",
            Slug = "JasperFx/stoat",
            Host = "github.com",
            Description = "agent coordination",
            DefaultBranch = "main",
            Publishes = ["Stoat"],
            Consumes = ["JasperFx"],
            CiWorkflows = ["tests"],
            Gates = [new RepositoryGate("CommitGate", "./build.sh CommitGate", [], null)],
            Pack = new RepositoryPack("dotnet pack -o {feed} -p:Version={version}", null, ["Stoat"], "jeremy", at),
            CiOff = new RepositoryCiOff("Actions queue", "jeremy", at),
            RunnerLaunches = [new RepositoryRunnerLaunch("box", "/code/stoat", "claude", 2, "--dangerously-skip-permissions", "jeremy", at)],
            DependsOn = new Dictionary<string, string?> { ["JasperFx/jasperfx"] = "core" },
            Notes = [new RepositoryNote("a note", "jeremy", at)],
            Archived = true,
            CreatedAt = at,
            UpdatedAt = at,
            LastChangedBy = "jeremy",
            Version = 7,
        };

        var clone = original.Clone();

        foreach (var property in typeof(RepositoryRecord).GetProperties().Where(x => x.CanRead && x.CanWrite))
        {
            var expected = property.GetValue(original);
            var actual = property.GetValue(clone);
            expected.ShouldNotBeNull($"the test sets no value for {property.Name}: give it one, so the clone is checked for it");
            if (expected is IEnumerable sequence and not string)
                ((IEnumerable)actual!).Cast<object>().ShouldBe(sequence.Cast<object>(), $"Clone() drops {property.Name}");
            else
                actual.ShouldBe(expected, $"Clone() drops {property.Name}");
        }
    }
}
