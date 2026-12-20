using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Identity.Application.Abstractions;
using Identity.Domain;
using Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Api.Tests;

public sealed class PasswordRecoveryWorkflowTests
{
    private const string Email = "reset@example.test";
    private const string NewPassword = "Local.Test-NewPassword123";

    [Fact]
    public async Task Reset_uses_one_token_and_revokes_the_previous_session()
    {
        await using var api = new RecoveryApiFactory();
        using var client = api.CreateClient();
        var userId = await WorkflowApiFactory.LoginAsync(client, Email);
        using var originalSession = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = Email, password = "Local.Test-Password123"
        });
        var session = await originalSession.Content.ReadFromJsonAsync<Session>();
        Assert.NotNull(session);

        using var unknown = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = "missing@example.test" });
        Assert.Null(api.Sender.Token);
        using var known = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = Email });
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        var token = Assert.IsType<string>(api.Sender.Token);

        const string expiredToken = "expired-test-token";
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expiredToken)));
            db.PasswordResetTokens.Add(PasswordResetToken.Create(userId, tokenHash, DateTime.UtcNow.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }

        using var invalid = await ResetAsync(client, "incorrect-test-token");
        using var expired = await ResetAsync(client, expiredToken);
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Equal(invalid.StatusCode, expired.StatusCode);
        using var consumed = await ResetAsync(client, token);
        Assert.Equal(HttpStatusCode.NoContent, consumed.StatusCode);
        using var repeated = await ResetAsync(client, token);
        Assert.Equal(HttpStatusCode.Unauthorized, repeated.StatusCode);

        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { session.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = NewPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Recovery_request_limit_applies_even_for_unknown_accounts()
    {
        await using var api = new RecoveryApiFactory();
        using var client = api.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            using var accepted = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = $"missing{i}@example.test" });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        using var rejected = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = "another@example.test" });
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Null(api.Sender.Token);
    }

    [Fact]
    public async Task An_update_from_a_stale_token_read_cannot_consume_it_again()
    {
        await using var api = new RecoveryApiFactory();
        using var client = api.CreateClient();
        await WorkflowApiFactory.LoginAsync(client, Email);
        using var requested = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = Email });
        requested.EnsureSuccessStatusCode();

        await using var firstScope = api.Services.CreateAsyncScope();
        await using var secondScope = api.Services.CreateAsyncScope();
        var firstDb = firstScope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var secondDb = secondScope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var id = firstDb.PasswordResetTokens.Single().Id;
        var first = await firstDb.PasswordResetTokens.FindAsync(id);
        var second = await secondDb.PasswordResetTokens.FindAsync(id);
        first!.MarkUsed();
        second!.MarkUsed();
        await firstDb.SaveChangesAsync();
        await Assert.ThrowsAsync<PasswordResetTokenConcurrencyException>(() => secondDb.SaveChangesAsync());
    }

    private static Task<HttpResponseMessage> ResetAsync(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/password/reset", new { email = Email, token, newPassword = NewPassword });

    private sealed record Session(string RefreshToken);

    private sealed class RecoveryApiFactory : WorkflowApiFactory
    {
        public CapturingSender Sender { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPasswordResetEmailSender>();
                services.AddSingleton<IPasswordResetEmailSender>(Sender);
            });
        }
    }

    private sealed class CapturingSender : IPasswordResetEmailSender
    {
        public string? Token { get; private set; }

        public Task SendAsync(Guid userId, string token, CancellationToken cancellationToken)
        {
            Token = token;
            return Task.CompletedTask;
        }
    }
}
