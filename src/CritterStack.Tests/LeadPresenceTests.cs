using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// Whether a plan's lead is alive, since session observation came back (critterstack#17): the session probe's word when it sees
/// the lead's session, else whether the lead was heard from lately. Routing, relays and taking the lead all read this one rule.
/// </summary>
public class LeadPresenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly PlanLead Lead = new("lead-session", "net11-lead", Now.AddHours(-1));

    private static AgentSessionCache probed(string state)
    {
        var sessions = new AgentSessionCache();
        sessions.Upsert(new AgentSessionObservation("lead-session", "a session", "/code/wolverine", "/code/wolverine", "wolverine", true,
            "main", 100, "2.1.238", "cli", state, state == SessionStates.Stopped ? StopCauses.EndedIdle : null,
            Now.AddHours(-1), Now, [], Now));
        return sessions;
    }

    private static LeadPresence heard(TimeSpan ago)
    {
        var leads = new LeadPresence();
        leads.Heard("lead-session", Now - ago);
        return leads;
    }

    [Fact]
    public void a_lead_the_probe_sees_stopped_is_gone_however_lately_it_called()
    {
        QuestionRouting.IsLive(Lead, heard(TimeSpan.FromMinutes(1)), probed(SessionStates.Stopped), Now).ShouldBeFalse();
    }

    [Fact]
    public void a_lead_the_probe_sees_working_or_between_turns_is_alive_without_a_call()
    {
        QuestionRouting.IsLive(Lead, new LeadPresence(), probed(SessionStates.Running), Now).ShouldBeTrue();
        QuestionRouting.IsLive(Lead, new LeadPresence(), probed(SessionStates.Idle), Now).ShouldBeTrue();
        QuestionRouting.IsLive(Lead, heard(TimeSpan.FromHours(2)), probed(SessionStates.AwaitingInput), Now).ShouldBeTrue();
    }

    [Fact]
    public void a_lead_no_probe_here_sees_is_alive_while_it_keeps_calling()
    {
        // Another machine, or the cloud: no session file here, so its calls are its sign of life.
        QuestionRouting.IsLive(Lead, heard(TimeSpan.FromMinutes(3)), new AgentSessionCache(), Now).ShouldBeTrue();
        QuestionRouting.IsLive(Lead, heard(LeadPresence.Window + TimeSpan.FromMinutes(1)), new AgentSessionCache(), Now).ShouldBeFalse();
        QuestionRouting.IsLive(Lead, heard(TimeSpan.FromMinutes(3)), probed(SessionStates.Unknown), Now).ShouldBeTrue();
    }

    [Fact]
    public void a_lead_neither_seen_nor_heard_from_is_never_alive()
    {
        QuestionRouting.IsLive(Lead, new LeadPresence(), new AgentSessionCache(), Now).ShouldBeFalse();
        QuestionRouting.IsLive(null, heard(TimeSpan.Zero), probed(SessionStates.Running), Now).ShouldBeFalse();
    }
}
