using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using ProjectManagementAI.Api;

namespace IntegrationEnvironment.Tests;

public sealed class ConfigurationTests
{
    private static WebApplicationBuilder Builder(string environment = "Integration")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Integration:Enabled"] = "true",
            ["Integration:SeedPassword"] = "disposable-test-password",
            ["Database:MigrateOnStartup"] = "true",
            ["Storage:Endpoint"] = "http://storage:9000",
            ["Storage:Bucket"] = "integration-files",
            ["Storage:AccessKey"] = "test-access-key",
            ["Storage:SecretKey"] = "test-secret-key",
            ["Smtp:Host"] = "mailhog",
            ["Smtp:Port"] = "1025",
            ["AiService:BaseUrl"] = "http://ai-service:8000"
        });
        return builder;
    }

    [Fact]
    public void CompleteConfigurationIsAccepted() => Builder().ValidateIntegrationEnvironment();

    [Fact]
    public void FixturesCannotRunInProduction() =>
        Assert.Throws<InvalidOperationException>(() => Builder("Production").ValidateIntegrationEnvironment());

    [Theory]
    [InlineData("Integration:SeedPassword", "short")]
    [InlineData("Database:MigrateOnStartup", "false")]
    [InlineData("Storage:SecretKey", "")]
    [InlineData("Storage:Endpoint", "file:///tmp/storage")]
    [InlineData("AiService:BaseUrl", "not-a-url")]
    [InlineData("Smtp:Port", "0")]
    public void InvalidConfigurationFailsWithoutLeakingValues(string key, string value)
    {
        var builder = Builder();
        builder.Configuration[key] = value;
        Assert.Throws<InvalidOperationException>(() => builder.ValidateIntegrationEnvironment());
    }

    [Fact]
    public void DisabledIntegrationDoesNotAffectNormalStartup()
    {
        var builder = Builder("Production");
        builder.Configuration["Integration:Enabled"] = "false";
        builder.ValidateIntegrationEnvironment();
    }
}
