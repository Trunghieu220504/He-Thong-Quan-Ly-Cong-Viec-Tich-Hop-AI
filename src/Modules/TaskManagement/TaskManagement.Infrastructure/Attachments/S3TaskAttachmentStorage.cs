using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TaskManagement.Application.Abstractions;

namespace TaskManagement.Infrastructure.Attachments;

internal sealed class TaskAttachmentStorageOptions
{
    public string Endpoint { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public string Bucket { get; set; } = string.Empty;
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;

    public bool IsConfigured => Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps ||
            (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
        !string.IsNullOrWhiteSpace(Bucket) && !string.IsNullOrWhiteSpace(Region) &&
        !string.IsNullOrWhiteSpace(AccessKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

internal sealed class S3TaskAttachmentStorage : ITaskAttachmentStorage, IDisposable
{
    private readonly TaskAttachmentStorageOptions _options;
    private readonly IAmazonS3? _client;

    public S3TaskAttachmentStorage(IOptions<TaskAttachmentStorageOptions> options)
    {
        _options = options.Value;
        if (_options.IsConfigured)
            _client = new AmazonS3Client(new BasicAWSCredentials(_options.AccessKey, _options.SecretKey),
                new AmazonS3Config
                {
                    ServiceURL = _options.Endpoint,
                    AuthenticationRegion = _options.Region,
                    ForcePathStyle = true,
                    MaxErrorRetry = 1
                });
    }

    public bool IsConfigured => _client is not null;

    public Task UploadAsync(string key, Stream content, CancellationToken ct) => WithTimeoutAsync(
        token => _client!.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = content,
            ContentType = "application/octet-stream",
            AutoCloseStream = false
        }, token), ct);

    public Task DeleteAsync(string key, CancellationToken ct) => WithTimeoutAsync(
        token => _client!.DeleteObjectAsync(_options.Bucket, key, token), ct);

    public async Task<string> GetDownloadUrlAsync(string key, string fileName, DateTime expiresAtUtc)
    {
        try
        {
            return await _client!.GetPreSignedURLAsync(new GetPreSignedUrlRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                Expires = expiresAtUtc,
                ResponseHeaderOverrides = new ResponseHeaderOverrides
                {
                    CacheControl = "private, no-store",
                    ContentType = "application/octet-stream",
                    ContentDisposition = $"attachment; filename=\"attachment\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}"
                }
            });
        }
        catch (AmazonClientException ex)
        {
            throw new TaskAttachmentStorageException(ex);
        }
    }

    private static async Task WithTimeoutAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await operation(timeout.Token);
        }
        catch (Exception ex) when (ex is AmazonServiceException or AmazonClientException or HttpRequestException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new TaskAttachmentStorageException(ex);
        }
    }

    public void Dispose() => _client?.Dispose();
}
