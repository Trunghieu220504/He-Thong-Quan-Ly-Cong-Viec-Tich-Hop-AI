using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProjectManagementAI.Api.Health;

namespace IntegrationEnvironment.Tests;

public sealed class ReadinessTests
{
    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class Factory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static IntegrationReadinessHealthCheck Check(HttpClient client, int port) => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Endpoint"] = "http://storage:9000",
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = port.ToString()
        }).Build(), new Factory(client));

    [Fact]
    public async Task StorageFailureIsUnhealthy()
    {
        using var client = new HttpClient(new Handler(HttpStatusCode.ServiceUnavailable));
        var result = await Check(client, 1).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Theory]
    [InlineData("220 test SMTP ready\r\n", HealthStatus.Healthy)]
    [InlineData("421 SMTP unavailable\r\n", HealthStatus.Unhealthy)]
    public async Task SmtpMustReturnReadyGreeting(string greeting, HealthStatus expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            await connection.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(greeting), timeout.Token);
        }, timeout.Token);
        using var client = new HttpClient(new Handler(HttpStatusCode.OK));
        var result = await Check(client, port).CheckHealthAsync(new HealthCheckContext(), timeout.Token);
        await server;
        Assert.Equal(expected, result.Status);
    }
}
