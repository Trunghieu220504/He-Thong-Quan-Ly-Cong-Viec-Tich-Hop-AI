using System.Net;
using System.Net.Http.Json;
using Identity.Application.Abstractions;
using Identity.Domain;
using Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class RefreshSessionWorkflowTests
{
    [Fact]
    public async Task Refresh_rotates_once_and_logout_revokes_the_new_session()
    {
        await using var api = new WorkflowApiFactory();
        using var client = api.CreateClient();
        const string email = "sessions@example.test";
        await WorkflowApiFactory.LoginAsync(client, email);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Local.Test-Password123" });
        login.EnsureSuccessStatusCode();
        var original = (await login.Content.ReadFromJsonAsync<Tokens>())!;

        using var wrongKind = await RefreshAsync(client, original.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKind.StatusCode);
        using var rotated = await RefreshAsync(client, original.RefreshToken);
        rotated.EnsureSuccessStatusCode();
        var next = (await rotated.Content.ReadFromJsonAsync<Tokens>())!;
        Assert.NotEqual(original.RefreshToken, next.RefreshToken);

        using var staleTab = await RefreshAsync(client, original.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, staleTab.StatusCode);
        using var nextRotation = await RefreshAsync(client, next.RefreshToken);
        nextRotation.EnsureSuccessStatusCode();
        var current = (await nextRotation.Content.ReadFromJsonAsync<Tokens>())!;

        using var logout = await client.PostAsJsonAsync("/api/auth/logout", new { current.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var afterLogout = await RefreshAsync(client, current.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task Losing_rotation_rolls_back_its_successor_session()
    {
        await using var api = new WorkflowApiFactory();
        using var client = api.CreateClient();
        var userId = await WorkflowApiFactory.LoginAsync(client, "concurrent@example.test");

        await using var first = api.Services.CreateAsyncScope();
        await using var second = api.Services.CreateAsyncScope();
        var firstDb = first.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var original = await firstDb.RefreshSessions.SingleAsync();
        var stale = (await secondDb.RefreshSessions.FindAsync(original.Id))!;
        var expiry = DateTime.UtcNow.AddHours(1);
        var winner = RefreshSession.Create(userId, new string('A', 64), expiry);
        var loser = RefreshSession.Create(userId, new string('B', 64), expiry);
        original.Revoke(winner.Id);
        stale.Revoke(loser.Id);
        firstDb.RefreshSessions.Add(winner);
        secondDb.RefreshSessions.Add(loser);

        await firstDb.SaveChangesAsync();
        await Assert.ThrowsAsync<RefreshSessionConcurrencyException>(() => secondDb.SaveChangesAsync());
        Assert.Equal(winner.Id, await firstDb.RefreshSessions.Where(s => s.RevokedAtUtc == null).Select(s => s.Id).SingleAsync());
        Assert.False(await firstDb.RefreshSessions.AnyAsync(s => s.Id == loser.Id));
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

    private sealed record Tokens(string AccessToken, string RefreshToken);
}
