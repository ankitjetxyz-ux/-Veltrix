namespace Veltrix.Tests.State;

using System.IO.Pipes;
using System.Text.Json;
using Veltrix.Core.Models;
using Veltrix.Service.Hosting;
using Veltrix.Service.Ipc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

public sealed class AgentRecoveryTests
{
    [Fact]
    public async Task RecoveryOnlyHostAnswersHealthAndRejectsControlWithoutProviders()
    {
        var prefix = "Veltrix.Test." + Guid.NewGuid().ToString("N");
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new AgentRuntime(true) { ConfigurationError = "Unreadable test configuration" });
        builder.Services.Configure<IpcOptions>(options => options.PipeName = prefix);
        builder.Services.AddHostedService<IpcServerService>();
        using var host = builder.Build();
        await host.StartAsync();

        var endpoint = AgentProtocol.SessionPipeName(prefix);
        try
        {
            var reply = await RequestAsync(endpoint + ".query", new("get_health"));
            Assert.True(reply.Success);
            var health = JsonSerializer.Deserialize<AgentHealth>(Assert.IsType<string>(reply.Data));
            Assert.NotNull(health);
            Assert.Equal(AgentProtocol.CurrentVersion, health.Protocol);
            Assert.True(health.Ready);
            Assert.True(health.SafeMode);
            Assert.Equal("Unreadable test configuration", health.ConfigurationError);

            var refused = await RequestAsync(endpoint, new("set_system_control", ProtocolVersion: AgentProtocol.CurrentVersion));
            Assert.False(refused.Success);
            Assert.Contains("Safe mode", refused.Error);
            var mismatch = await RequestAsync(endpoint + ".query", new("get_status", ProtocolVersion: 1));
            Assert.False(mismatch.Success);
            Assert.Contains("protocol", mismatch.Error);
            var reconnect = await RequestAsync(endpoint + ".query", new("get_health"));
            Assert.True(reconnect.Success);
        }
        finally { await host.StopAsync(); }
    }

    private static async Task<IpcResponse> RequestAsync(string endpoint, IpcRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), timeout.Token);
        var line = await reader.ReadLineAsync(timeout.Token);
        return JsonSerializer.Deserialize<IpcResponse>(Assert.IsType<string>(line))!;
    }
}
