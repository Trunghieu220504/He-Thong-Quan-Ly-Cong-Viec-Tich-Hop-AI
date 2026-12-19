using System.Globalization;
using System.Security.Claims;
using Dashboard.Api.Reports;
using Dashboard.Application.Reports;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SharedKernel;

namespace Dashboard.Api.Endpoints;

internal static class WeeklyReportEndpoints
{
    internal static void MapWeeklyReportEndpoint(this IEndpointRouteBuilder app) => app
        .MapGet("/api/projects/{projectId:guid}/reports/weekly", GetAsync)
        .WithTags("Dashboard").RequireAuthorization();

    private static async Task<IResult> GetAsync(Guid projectId, ClaimsPrincipal user, HttpResponse response,
        ISender sender, DateOnly start, DateOnly end, string timeZone, string? asOf, string? format,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(user.FindFirstValue("sub"), out var userId)) return Results.Unauthorized();

        var representation = format?.ToLowerInvariant() ?? "json";
        if (representation is not ("json" or "csv" or "pdf"))
            return Results.Problem(statusCode: 400, detail: "Định dạng báo cáo phải là json, csv hoặc pdf.");

        DateTimeOffset? snapshotAt = null;
        if (asOf is not null)
        {
            string[] formats = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
            if (!DateTimeOffset.TryParseExact(asOf, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed))
                return Results.Problem(statusCode: 400, detail: "Thời điểm thống kê phải gồm giờ và độ lệch UTC.");
            snapshotAt = parsed;
        }

        var result = await sender.Send(new GetWeeklyReportQuery(projectId, userId, start, end, timeZone, snapshotAt),
            cancellationToken);
        response.Headers.CacheControl = "no-store";
        if (result.IsFailure)
            return Results.Problem(statusCode: result.ErrorType switch
            {
                ErrorType.NotFound => 404,
                ErrorType.Forbidden => 403,
                ErrorType.Validation => 400,
                _ => 503,
            }, detail: result.Error);

        var report = result.Value!;
        var fileName = FormattableString.Invariant($"weekly-report-{report.Period.Start:yyyy-MM-dd}-{report.Period.End:yyyy-MM-dd}");
        return representation switch
        {
            "csv" => Results.Stream(stream => WeeklyReportCsv.WriteAsync(stream, report.Period,
                report.Snapshot.Tasks.ToAsyncEnumerable(), cancellationToken), WeeklyReportCsv.ContentType, fileName + ".csv"),
            "pdf" => Results.Stream(stream => WeeklyReportPdf.WriteAsync(stream, report.Period,
                report.Snapshot.Tasks.ToAsyncEnumerable(), cancellationToken), WeeklyReportPdf.ContentType, fileName + ".pdf"),
            _ => Results.Ok(new
            {
                report.ProjectId,
                report.Period.Start,
                report.Period.End,
                TimeZone = report.Period.TimeZone.Id,
                report.Period.AsOfUtc,
                report.Snapshot,
            }),
        };
    }
}
