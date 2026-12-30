namespace HrSystem.IntegrationTests;

/// <summary>
/// Trait for tests that prove a bug that is still open. They stay red until the phase named
/// in the value fixes the bug (PHASES_ROADMAP.md). CI runs: dotnet test --filter "KnownFailure!=true"
/// and the tracking job runs them alone to measure progress.
/// Usage: [Trait(KnownFailure.Name, "true"), Trait(KnownFailure.Phase, "P1")]
/// </summary>
public static class KnownFailure
{
    public const string Name = "KnownFailure";
    public const string Phase = "FixedIn";
}
