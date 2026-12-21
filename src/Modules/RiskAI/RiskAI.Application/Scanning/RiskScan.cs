using Projects.Contracts;
using RiskAI.Application.Risk.GetTaskRisk;
using RiskAI.Contracts;
using RiskAI.Domain;

namespace RiskAI.Application.Scanning;

public sealed record RiskScanTask(Guid TaskId, Guid ProjectId, int TaskVersion, DateTimeOffset? DueAtUtc,
    Guid? AssigneeId, double? EstimatedHours, double? ProgressPercent, bool IsEligible);

public sealed record RiskScanPage(IReadOnlyList<RiskScanTask> Tasks, string? NextCursor);

// RiskAI's input port. The adapter maps the public Task contract from PMS-214.
public interface IRiskScanTasks
{
    Task<RiskScanPage> ReadPageAsync(string? cursor, int limit, CancellationToken cancellationToken);
    Task<RiskScanTask?> GetCurrentAsync(Guid taskId, CancellationToken cancellationToken);
}

// A prediction adapter must reject simulated/fallback models and return the version used for this prediction.
public interface IApprovedRiskPredictor
{
    Task<(RiskLevel Level, string ModelVersion)> PredictAsync(RiskAiRequest request, CancellationToken cancellationToken);
}

public interface IRiskAssessmentWriter
{
    Task<RiskAssessmentChange> SaveAsync(RiskAssessment assessment, TimeSpan alertCooldown,
        CancellationToken cancellationToken = default);
}

public sealed record RiskScanOptions(int PageSize, int MaxConcurrency, TimeSpan PredictionTimeout, TimeSpan AlertCooldown);

public sealed record RiskScanResult(int Recorded, int AlertsQueued, int Unavailable);

public sealed class RiskScanner(IRiskScanTasks tasks, IApprovedRiskPredictor predictor, IRiskAssessmentWriter writer,
    TimeProvider clock, IProjectsModuleApi? projects = null)
{
    public async Task<RiskScanResult> RunAsync(RiskScanOptions options, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.PageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxConcurrency);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.PredictionTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.AlertCooldown, TimeSpan.Zero);

        var asOf = clock.GetUtcNow();
        var recorded = 0;
        var alertsQueued = 0;
        var unavailable = 0;
        string? cursor = null;
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            var page = await tasks.ReadPageAsync(cursor, options.PageSize, cancellationToken);
            var eligible = await EligibleTasksAsync(page, cancellationToken);
            var predictions = new (RiskLevel Level, string ModelVersion)?[eligible.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, eligible.Length), new ParallelOptions
            {
                MaxDegreeOfParallelism = options.MaxConcurrency,
                CancellationToken = cancellationToken,
            }, async (index, token) => predictions[index] = await PredictAsync(eligible[index], asOf, options, token));

            // The Task contract can be scoped to a single DbContext. Only AI calls run in parallel.
            for (var index = 0; index < eligible.Length; index++)
            {
                if (predictions[index] is not { } prediction)
                {
                    unavailable++;
                    continue;
                }

                var task = eligible[index];
                if (await tasks.GetCurrentAsync(task.TaskId, cancellationToken) != task)
                    continue;
                if (projects is not null && !await projects.IsProjectActiveAsync(task.ProjectId, cancellationToken))
                    continue;

                var assessment = new RiskAssessment(task.TaskId, task.ProjectId, task.TaskVersion,
                    task.DueAtUtc!.Value, task.AssigneeId, asOf, prediction.Level, prediction.ModelVersion);
                var change = await writer.SaveAsync(assessment, options.AlertCooldown, cancellationToken);
                if (change != RiskAssessmentChange.Stale) recorded++;
                if (change == RiskAssessmentChange.AlertQueued) alertsQueued++;
            }

            cursor = page.NextCursor;
            if (cursor is not null && !seenCursors.Add(cursor))
                throw new InvalidOperationException("Task snapshot pagination returned a repeated cursor.");
        } while (cursor is not null);

        return new RiskScanResult(recorded, alertsQueued, unavailable);
    }

    private async Task<RiskScanTask[]> EligibleTasksAsync(RiskScanPage page, CancellationToken ct)
    {
        var eligible = page.Tasks.Where(task => task.IsEligible && task.DueAtUtc is not null).ToArray();
        if (projects is null) return eligible;

        var active = new HashSet<Guid>();
        foreach (var projectId in eligible.Select(task => task.ProjectId).Distinct())
        {
            if (await projects.IsProjectActiveAsync(projectId, ct))
                active.Add(projectId);
        }
        return eligible.Where(task => active.Contains(task.ProjectId)).ToArray();
    }

    private async Task<(RiskLevel Level, string ModelVersion)?> PredictAsync(RiskScanTask task, DateTimeOffset asOf,
        RiskScanOptions options, CancellationToken cancellationToken)
    {
        var request = new RiskAiRequest(task.TaskId, task.EstimatedHours,
            GetTaskRiskQueryHandler.DaysUntilDue(task.DueAtUtc?.UtcDateTime, asOf), task.ProgressPercent);
        using var timeout = new CancellationTokenSource(options.PredictionTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var result = await predictor.PredictAsync(request, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (RiskAiUnavailableException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

    }
}
