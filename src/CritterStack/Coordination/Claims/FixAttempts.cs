namespace CritterStack.Coordination.Claims;

// Events earlier versions appended to a claim's stream when an agent was resumed on its own pull request. Nothing appends them now
// and they fold to nothing: they stay so a stream that carries them still loads.

public record FixAttemptReported(string Cause, int Attempt, int Max, string Head, string PullRequest, string By, DateTimeOffset At, string? BaseTip = null);

public record FixAttemptGivenBack(string Key, string By, DateTimeOffset At);

public record FixAttemptsCleared(string By, DateTimeOffset At);
