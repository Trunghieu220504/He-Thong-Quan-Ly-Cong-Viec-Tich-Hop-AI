using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskManagement.Application.Abstractions;
using TaskManagement.Application.Tasks.Attachments;
using TaskManagement.Application.Tasks.Collaboration;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskAttachmentWorkflowTests
{
    [Fact]
    public async Task Attachments_validate_uploads_check_current_membership_and_record_audit()
    {
        await using var api = new AttachmentApiFactory();
        using var owner = api.CreateClient();
        using var viewer = api.CreateClient();
        await LoginAsync(owner, "attachment-owner@example.test");
        var viewerId = await LoginAsync(viewer, "attachment-viewer@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Files" });
        var task = await CreateAsync(owner, $"/api/projects/{project}/tasks", new { title = "Attach proof", priority = "Low" });
        var url = $"/api/tasks/{task}/attachments";
        using var outsider = await viewer.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, outsider.StatusCode);
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{project}/members", new { userId = viewerId, role = "Viewer" });
        membership.EnsureSuccessStatusCode();

        var pdf = "%PDF-1.4\n"u8.ToArray();
        using var deniedUpload = await UploadAsync(viewer, url, "file.pdf", pdf);
        Assert.Equal(HttpStatusCode.Forbidden, deniedUpload.StatusCode);
        using var badName = await UploadAsync(owner, url, "../file.pdf", pdf);
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        using var badType = await UploadAsync(owner, url, "file.png", pdf);
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
        using var oversized = await UploadAsync(owner, url, "file.pdf", new byte[TaskAttachmentService.MaxFileBytes + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);

        api.Storage.FailUpload = true;
        using var failed = await UploadAsync(owner, url, "failed.pdf", pdf);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<TaskAttachmentDto[]>(url))!);
        api.Storage.FailUpload = false;
        using var uploaded = await UploadAsync(owner, url, "Báo cáo.pdf", pdf);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var file = (await uploaded.Content.ReadFromJsonAsync<TaskAttachmentDto>())!;
        Assert.Equal("Báo cáo.pdf", file.FileName);
        Assert.Equal(file.Id, Assert.Single((await viewer.GetFromJsonAsync<TaskAttachmentDto[]>(url))!).Id);
        Assert.Equal($"task-attachments/{project:N}/{task:N}/{file.Id:N}", api.Storage.UploadedKey);
        Assert.Equal(pdf, api.Storage.UploadedBytes);

        var downloadUrl = url + $"/{file.Id}/download";
        using var download = await viewer.GetAsync(downloadUrl);
        download.EnsureSuccessStatusCode();
        Assert.True(download.Headers.CacheControl?.NoStore);
        var link = (await download.Content.ReadFromJsonAsync<TaskAttachmentDownload>())!;
        Assert.InRange(link.ExpiresAtUtc, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2));
        using var deniedDelete = await viewer.DeleteAsync(url + $"/{file.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, deniedDelete.StatusCode);
        using var removed = await owner.DeleteAsync(url + $"/{file.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var missing = await viewer.GetAsync(downloadUrl);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var audit = (await owner.GetFromJsonAsync<TaskAuditDto[]>($"/api/tasks/{task}/audit"))!;
        var changes = audit.Where(row => row.Action.StartsWith("task.attachment.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "task.attachment.deleted", "task.attachment.added" }, changes.Select(row => row.Action));
        Assert.Equal(file.Id.ToString(), changes[0].BeforeValue);
        Assert.Equal(file.Id.ToString(), changes[1].AfterValue);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string url, string name, byte[] bytes)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", name);
        return await client.PostAsync(url, form);
    }

    private sealed class AttachmentApiFactory : WorkflowApiFactory
    {
        public TestStorage Storage { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<ITaskAttachmentStorage>(Storage)));
        }
    }

    private sealed class TestStorage : ITaskAttachmentStorage
    {
        public bool IsConfigured => true;
        public bool FailUpload { get; set; }
        public string? UploadedKey { get; private set; }
        public byte[]? UploadedBytes { get; private set; }

        public async Task UploadAsync(string key, Stream content, CancellationToken ct)
        {
            if (FailUpload)
                throw new TaskAttachmentStorageException(new IOException("Simulated upload failure."));
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            UploadedKey = key;
            UploadedBytes = buffer.ToArray();
        }

        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
        public Task<string> GetDownloadUrlAsync(string key, string fileName, DateTime expiresAtUtc) =>
            Task.FromResult("https://files.example.test/private/download");
    }
}
