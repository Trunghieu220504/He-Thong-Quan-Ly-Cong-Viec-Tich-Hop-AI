using System.Collections.Concurrent;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;

namespace RiskAI.Tests;

public sealed class RiskScannerTests
{
    private static readonly DateTimeOffset ScanTime = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly RiskScanOptions Options = new(3, 2, TimeSpan.FromSeconds(5), TimeSpan.FromHours(6));

    [Fact]
    public async Task ScansAllPagesAndDropsTasksThatChangeDuringPrediction()
    {
        var current = TaskSnapshot(ScanTime.AddMinutes(-1));
        var changed = TaskSnapshot(ScanTime.AddDays(1));
        var later = TaskSnapshot(ScanTime.AddDays(2));
        var archived = TaskSnapshot(ScanTime.AddDays(1)) with { IsEligible = false };
        var withoutDueDate = TaskSnapshot(null);
        var tasks = new Snapshots([current, changed, archived], [later, withoutDueDate]);
        tasks.Current[changed.TaskId] = changed with { TaskVersion = 3, AssigneeId = Guid.NewGuid() };
        var writer = new Writer();
        var requests = new ConcurrentBag<RiskAiRequest>();
        var scanner = new RiskScanner(tasks, new Predictor((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult((RiskLevel.High, "approved-v1"));
        }), writer, new FixedClock());

        var result = await scanner.RunAsync(Options, CancellationToken.None);

        Assert.Equal(new RiskScanResult(2, 2, 0), result);
        Assert.Equal(new string?[] { null, "next" }, tasks.Cursors);
        Assert.Equal(3, requests.Count);
        Assert.Contains(requests, request => request.TaskId == current.TaskId && request.DaysUntilDue == -1);
        Assert.Equal(new[] { current.TaskId, later.TaskId }, writer.Assessments.Select(x => x.TaskId));
        Assert.All(writer.Assessments, x => Assert.Equal(ScanTime, x.AsOfUtc));
    }

    [Fact]
    public async Task TimeoutAndAiFailureLeaveStateUntouchedAndNextScanCanRecover()
    {
        var slow = TaskSnapshot(ScanTime.AddDays(1));
        var unavailable = TaskSnapshot(ScanTime.AddDays(2));
        var tasks = new Snapshots([slow, unavailable]);
        var writer = new Writer();
        var recover = false;
        var scanner = new RiskScanner(tasks, new Predictor(async (request, ct) =>
        {
            if (recover) return (RiskLevel.Low, "approved-v1");
            if (request.TaskId == slow.TaskId) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new RiskAiUnavailableException("Service is down.");
        }), writer, TimeProvider.System);

        var first = await scanner.RunAsync(Options with { PredictionTimeout = TimeSpan.FromMilliseconds(25) },
            CancellationToken.None);
        Assert.Equal(new RiskScanResult(0, 0, 2), first);
        Assert.Empty(writer.Assessments);

        recover = true;
        var second = await scanner.RunAsync(Options, CancellationToken.None);
        Assert.Equal(new RiskScanResult(2, 0, 0), second);
    }

    private static RiskScanTask TaskSnapshot(DateTimeOffset? dueAtUtc) =>
        new(Guid.NewGuid(), Guid.NewGuid(), 2, dueAtUtc, null, 8, 25, true);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ScanTime;
    }

    private sealed class Snapshots(RiskScanTask[] first, RiskScanTask[]? later = null) : IRiskScanTasks
    {
        public List<string?> Cursors { get; } = [];
        public Dictionary<Guid, RiskScanTask> Current { get; } = first.Concat(later ?? []).ToDictionary(x => x.TaskId);

        public Task<RiskScanPage> ReadPageAsync(string? cursor, int limit, CancellationToken cancellationToken)
        {
            Cursors.Add(cursor);
            return Task.FromResult(cursor is null ? new RiskScanPage(first, later is null ? null : "next")
                : new RiskScanPage(later!, null));
        }

        public Task<RiskScanTask?> GetCurrentAsync(Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult(Current.GetValueOrDefault(taskId));
    }

    private sealed class Predictor(Func<RiskAiRequest, CancellationToken, Task<(RiskLevel, string)>> predict)
        : IApprovedRiskPredictor
    {
        public Task<(RiskLevel Level, string ModelVersion)> PredictAsync(RiskAiRequest request,
            CancellationToken cancellationToken) => predict(request, cancellationToken);
    }

    private sealed class Writer : IRiskAssessmentWriter
    {
        public List<RiskAssessment> Assessments { get; } = [];

        public Task<RiskAssessmentChange> SaveAsync(RiskAssessment assessment, TimeSpan alertCooldown,
            CancellationToken cancellationToken = default)
        {
            Assessments.Add(assessment);
            return Task.FromResult(assessment.Level == RiskLevel.High ? RiskAssessmentChange.AlertQueued
                : RiskAssessmentChange.Recorded);
        }
    }
}
