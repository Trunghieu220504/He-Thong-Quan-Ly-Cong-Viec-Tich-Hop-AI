using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Projects.Contracts;
using Projects.Domain.Entities;
using Projects.Domain.Enums;
using Projects.Infrastructure;
using Projects.Infrastructure.Persistence;

namespace Projects.Tests;

/// <summary>
/// <see cref="IProjectsModuleApi"/> là đường nóng kiểm tra quyền của mọi module: kết quả phải đúng và chỉ tốn một
/// truy vấn nhẹ, không nạp cả dự án cùng danh sách thành viên.
/// </summary>
public sealed class ProjectsModuleApiTests
{
    [Theory]
    [InlineData(ProjectRole.Admin, "Admin")]
    [InlineData(ProjectRole.Member, "Member")]
    [InlineData(ProjectRole.Viewer, "Viewer")]
    public async Task Returns_the_role_name_of_each_member(ProjectRole role, string expected)
    {
        await using var f = await Fixture.CreateAsync();
        var owner = Guid.NewGuid();
        var user = Guid.NewGuid();
        var project = await f.SeedProjectAsync(owner, (user, role));

        Assert.Equal(expected, await f.Api.GetMemberRoleAsync(project.Id, user));
    }

    [Fact]
    public async Task Owner_role_is_returned_for_the_creator()
    {
        await using var f = await Fixture.CreateAsync();
        var owner = Guid.NewGuid();
        var project = await f.SeedProjectAsync(owner);

        Assert.Equal("Owner", await f.Api.GetMemberRoleAsync(project.Id, owner));
    }

    [Fact]
    public async Task Returns_null_for_a_non_member_and_an_unknown_project()
    {
        await using var f = await Fixture.CreateAsync();
        var project = await f.SeedProjectAsync(Guid.NewGuid());

        Assert.Null(await f.Api.GetMemberRoleAsync(project.Id, Guid.NewGuid()));
        Assert.Null(await f.Api.GetMemberRoleAsync(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public async Task Role_in_one_project_does_not_leak_into_another()
    {
        await using var f = await Fixture.CreateAsync();
        var user = Guid.NewGuid();
        var first = await f.SeedProjectAsync(Guid.NewGuid(), (user, ProjectRole.Admin));
        var second = await f.SeedProjectAsync(Guid.NewGuid(), (user, ProjectRole.Viewer));
        var third = await f.SeedProjectAsync(Guid.NewGuid());

        Assert.Equal("Admin", await f.Api.GetMemberRoleAsync(first.Id, user));
        Assert.Equal("Viewer", await f.Api.GetMemberRoleAsync(second.Id, user));
        Assert.Null(await f.Api.GetMemberRoleAsync(third.Id, user));
    }

    [Fact]
    public async Task ProjectExists_reflects_whether_the_project_is_stored()
    {
        await using var f = await Fixture.CreateAsync();
        var project = await f.SeedProjectAsync(Guid.NewGuid());

        Assert.True(await f.Api.ProjectExistsAsync(project.Id));
        Assert.False(await f.Api.ProjectExistsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Role_lookup_is_one_light_query_and_tracks_nothing()
    {
        await using var f = await Fixture.CreateAsync();
        var user = Guid.NewGuid();
        var project = await f.SeedProjectAsync(Guid.NewGuid(), (user, ProjectRole.Member));
        f.Commands.Reads.Clear();

        await f.Api.GetMemberRoleAsync(project.Id, user);

        var sql = Assert.Single(f.Commands.Reads);
        Assert.DoesNotContain("JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Description", sql, StringComparison.OrdinalIgnoreCase); // không nạp cột của Project
        Assert.Empty(f.Db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Existence_check_is_one_light_query_and_tracks_nothing()
    {
        await using var f = await Fixture.CreateAsync();
        var project = await f.SeedProjectAsync(Guid.NewGuid());
        f.Commands.Reads.Clear();

        await f.Api.ProjectExistsAsync(project.Id);

        var sql = Assert.Single(f.Commands.Reads);
        Assert.DoesNotContain("JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Description", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(f.Db.ChangeTracker.Entries());
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Reads.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class Fixture(ProjectsDbContext db, ServiceProvider provider, SqliteConnection connection,
        CommandRecorder commands) : IAsyncDisposable
    {
        public ProjectsDbContext Db { get; } = db;
        public IProjectsModuleApi Api { get; } = provider.GetRequiredService<IProjectsModuleApi>();
        public CommandRecorder Commands { get; } = commands;

        public static async Task<Fixture> CreateAsync()
        {
            var commands = new CommandRecorder();
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new ProjectsDbContext(new DbContextOptionsBuilder<ProjectsDbContext>()
                .UseSqlite(connection).AddInterceptors(commands).Options);
            await db.Database.EnsureCreatedAsync();

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=unused" }).Build();
            var services = new ServiceCollection();
            services.AddProjectsInfrastructure(configuration);
            services.AddScoped(_ => db);
            return new Fixture(db, services.BuildServiceProvider(), connection, commands);
        }

        public async Task<Project> SeedProjectAsync(Guid ownerId, params (Guid UserId, ProjectRole Role)[] members)
        {
            var project = Project.Create("Dự án", "mô tả", ownerId).Value!;
            foreach (var (userId, role) in members)
                Assert.True(project.AddMember(userId, role).IsSuccess);

            Db.Projects.Add(project);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return project;
        }

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
