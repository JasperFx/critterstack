using System.Reflection;
using ModelContextProtocol.Server;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Leads;

namespace Stoat.Tests;

/// <summary>
/// stoat#244's rule, for the tests that used to pin "no MCP twin": a person's control has an MCP twin only as a lead's relay. Every tool
/// whose name matches is declared on <see cref="LeadRelayTools"/> (which gates each call on the plan's live lead), names the person in
/// <c>relayFor</c> and the caller's session, and is kept off the worker profile a run-plan worker gets.
/// </summary>
internal static class RelayedControls
{
    public static IReadOnlyList<(Type Type, string Name, MethodInfo Method)> Tools()
        => typeof(PlanTools).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                .Select(m => (Type: t, Method: m, Name: m.GetCustomAttribute<McpServerToolAttribute>()?.Name)))
            .Where(x => x.Name is not null)
            .Select(x => (x.Type, x.Name!, x.Method))
            .ToList();

    /// <summary>The matching tools, after asserting each is only ever a lead's relay. At least one must match, or the check is vacuous.</summary>
    public static IReadOnlyList<string> OnlyTheLeadRelays(Func<string, bool> matches)
    {
        var tools = Tools().Where(x => matches(x.Name)).ToList();
        tools.ShouldNotBeEmpty("no tool matches: this control has no twin at all, so the check proves nothing");

        foreach (var (type, name, method) in tools)
        {
            type.ShouldBe(typeof(LeadRelayTools), $"{name} is a person's control and must be a lead's relay");
            method.GetParameters().Select(x => x.Name).ShouldContain("relayFor", $"{name} must name the person it relays for");
            method.GetParameters().Select(x => x.Name).ShouldContain("session", $"{name} must name the lead's session");
            McpProfiles.WorkerTools.ShouldNotContain(name, $"{name} must never reach a run-plan worker");
        }

        return tools.Select(x => x.Name).ToList();
    }
}
