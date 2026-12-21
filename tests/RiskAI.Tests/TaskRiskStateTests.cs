using RiskAI.Domain;

namespace RiskAI.Tests;

public sealed class TaskRiskStateTests
{
    private static readonly DateTimeOffset FirstScan = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(2);

    [Fact]
    public void QueuesOncePerHighRiskEpisodeIncludingLaterTaskVersions()
    {
        var first = Assessment(RiskLevel.High);
        var state = new TaskRiskState(first.TaskId);

        Assert.Equal(RiskAssessmentChange.AlertQueued, state.Record(first, Cooldown));

        var rescan = first with { TaskVersion = 2, AsOfUtc = FirstScan.AddHours(3), ModelVersion = "v2" };
        Assert.Equal(RiskAssessmentChange.Recorded, state.Record(rescan, Cooldown));
        Assert.Equal(FirstScan, state.LastAlertAtUtc);
        Assert.Equal(rescan.TaskVersion, state.TaskVersion);
        Assert.Equal(rescan.AsOfUtc, state.AsOfUtc);
        Assert.Equal(rescan.ModelVersion, state.ModelVersion);
    }

    [Fact]
    public void RejectsOlderTaskVersionsOlderObservationsAndExactRetries()
    {
        var first = Assessment(RiskLevel.Medium) with { TaskVersion = 2 };
        var state = new TaskRiskState(first.TaskId);
        state.Record(first, Cooldown);

        Assert.Equal(RiskAssessmentChange.Stale, state.Record(first with { Level = RiskLevel.High }, Cooldown));
        Assert.Equal(RiskAssessmentChange.Stale, state.Record(first with
        {
            TaskVersion = 1, AsOfUtc = FirstScan.AddMinutes(15), Level = RiskLevel.High,
        }, Cooldown));
        Assert.Equal(RiskAssessmentChange.Stale, state.Record(first with
        {
            AsOfUtc = FirstScan.AddMinutes(-15), Level = RiskLevel.High,
        }, Cooldown));
        Assert.Equal(RiskLevel.Medium, state.Level);
        Assert.Null(state.LastAlertAtUtc);
    }

    [Fact]
    public void SuppressesNewEpisodesDuringCooldownAndQueuesAgainAfterCooldown()
    {
        var first = Assessment(RiskLevel.High);
        var state = new TaskRiskState(first.TaskId);
        state.Record(first, Cooldown);
        state.Record(first with { Level = RiskLevel.Low, AsOfUtc = FirstScan.AddMinutes(10) }, Cooldown);

        var suppressed = first with { AsOfUtc = FirstScan.AddMinutes(15) };
        Assert.Equal(RiskAssessmentChange.Recorded, state.Record(suppressed, Cooldown));
        Assert.Equal(FirstScan, state.LastAlertAtUtc);

        state.Record(first with { Level = RiskLevel.Medium, AsOfUtc = FirstScan.AddHours(1) }, Cooldown);
        var later = first with { AsOfUtc = FirstScan + Cooldown };
        Assert.Equal(RiskAssessmentChange.AlertQueued, state.Record(later, Cooldown));
        Assert.Equal(later.AsOfUtc, state.LastAlertAtUtc);
    }

    private static RiskAssessment Assessment(RiskLevel level) => new(Guid.NewGuid(), Guid.NewGuid(), 1,
        FirstScan.AddDays(1), null, FirstScan, level, "v1");
}
