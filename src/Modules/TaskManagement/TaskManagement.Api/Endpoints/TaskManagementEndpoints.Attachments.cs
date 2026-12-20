using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using SharedKernel;
using TaskManagement.Application.Tasks.Attachments;

namespace TaskManagement.Api.Endpoints;

public static partial class TaskManagementEndpoints
{
    private static void MapTaskAttachments(RouteGroupBuilder group)
    {
        var files = group.MapGroup("/tasks/{taskId:guid}/attachments");
        files.MapPost("", UploadAttachmentAsync);
        files.MapGet("", async (Guid taskId, ClaimsPrincipal user, TaskAttachmentService service,
            CancellationToken ct, int page = 1, int pageSize = 50) =>
        {
            if (!TryGetUserId(user, out var actor))
                return Results.Unauthorized();
            var result = await service.ListAsync(taskId, actor, page, pageSize, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        files.MapGet("/{id:guid}/download", async (Guid taskId, Guid id, ClaimsPrincipal user,
            HttpResponse response, TaskAttachmentService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor))
                return Results.Unauthorized();
            response.Headers.CacheControl = "private, no-store";
            var result = await service.DownloadAsync(taskId, id, actor, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToAttachmentProblem(result);
        });
        files.MapDelete("/{id:guid}", async (Guid taskId, Guid id, ClaimsPrincipal user,
            TaskAttachmentService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor))
                return Results.Unauthorized();
            var result = await service.DeleteAsync(taskId, id, actor, ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });
    }

    private static async Task<IResult> UploadAttachmentAsync(
        Guid taskId, ClaimsPrincipal user, HttpRequest request, TaskAttachmentService service, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var actor))
            return Results.Unauthorized();
        if (request.ContentType?.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase) != true)
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (request.ContentLength > TaskAttachmentService.MaxRequestBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var bodyLimit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false } &&
            (bodyLimit.MaxRequestBodySize is null || bodyLimit.MaxRequestBodySize > TaskAttachmentService.MaxRequestBytes))
            bodyLimit.MaxRequestBodySize = TaskAttachmentService.MaxRequestBytes;

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = TaskAttachmentService.MaxRequestBytes
            }, ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest(new { error = "Nội dung tải lên không hợp lệ." });
        }

        if (form.Files.Count != 1 || form.Files.GetFile("file") is not { } file)
            return Results.BadRequest(new { error = "Cần gửi một tệp trong trường file." });
        if (file.Length > TaskAttachmentService.MaxFileBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        await using var content = file.OpenReadStream();
        var result = await service.UploadAsync(taskId, actor, file.FileName, file.Length, content, ct);
        return result.IsSuccess
            ? Results.Created($"/api/tasks/{taskId}/attachments/{result.Value!.Id}/download", result.Value)
            : ToAttachmentProblem(result);
    }

    private static IResult ToAttachmentProblem(Result result) => result.ErrorType == ErrorType.Failure
        ? Results.Problem(detail: result.Error, statusCode: StatusCodes.Status503ServiceUnavailable)
        : ToProblem(result);
}
