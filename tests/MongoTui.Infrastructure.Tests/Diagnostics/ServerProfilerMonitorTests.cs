using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using MongoTui.Application.Abstractions.Mongo;
using MongoTui.Application.Abstractions.Persistence;
using MongoTui.Application.Diagnostics;
using MongoTui.Application.Models;
using MongoTui.Application.Services;
using MongoTui.Domain.Diagnostics;
using MongoTui.Infrastructure.Diagnostics;

namespace MongoTui.Infrastructure.Tests.Diagnostics;

public sealed class ServerProfilerMonitorTests
{
    [Fact]
    public async Task Should_RestoreExpiredProfiler_WhenStatusRefreshIsBlockedOnAnotherServer()
    {
        var target = new MongoConnectionTarget("mongodb://localhost");
        var unavailable = new MongoConnectionTarget("mongodb://localhost:27018");
        var clock = A.Fake<TimeProvider>();
        var now = DateTimeOffset.UtcNow;
        A.CallTo(() => clock.GetUtcNow()).Returns(now);
        var gateway = A.Fake<IMongoDiagnosticsGateway>();
        var original = new ProfilerState("shop", ProfilingLevel.Off, new(), null, true, null);
        A.CallTo(() => gateway.GetProfilerStateAsync(target, "shop", A<CancellationToken>._))
            .ReturnsNextFromSequence(original, original with { Level = ProfilingLevel.All }, original with { Level = ProfilingLevel.All });
        var diagnostics = new DiagnosticsService(gateway, clock);
        await diagnostics.ApplyProfilerAsync(target, new(["shop"], ProfilingLevel.All, new(),
            ConfirmAll: true, RestoreOnExit: false, AutoDisableMinutes: 1), CancellationToken.None);
        A.CallTo(() => gateway.GetProfilerStateAsync(target, "shop", A<CancellationToken>._))
            .Returns(original with { Level = ProfilingLevel.All });
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => gateway.RestoreProfilerAsync(target, original, original.Options, true, A<CancellationToken>._))
            .Invokes(() => restored.TrySetResult());
        var polling = await BlockStatusRefreshAsync(diagnostics, gateway, unavailable, original);
        var settings = new DiagnosticsSettingsService(A.Fake<ISettingsStore>());
        using var monitor = new ServerProfilerMonitor(diagnostics, settings, new SlowQueryLogger(NullLogger<SlowQueryLogger>.Instance), clock);
        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await polling.WaitAsync(TimeSpan.FromSeconds(8));
            A.CallTo(() => clock.GetUtcNow()).Returns(now.AddMinutes(2));

            await restored.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally { await monitor.StopAsync(CancellationToken.None); }
    }

    private static async Task<Task> BlockStatusRefreshAsync(DiagnosticsService diagnostics, IMongoDiagnosticsGateway gateway,
        MongoConnectionTarget target, ProfilerState state)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<ProfilerState>(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => gateway.GetProfilerStateAsync(target, "shop", A<CancellationToken>._)).Returns(state).Once();
        await diagnostics.GetProfilerStateAsync(target, "shop", CancellationToken.None);
        A.CallTo(() => gateway.GetProfilerStateAsync(target, "shop", A<CancellationToken>._))
            .ReturnsLazily((MongoConnectionTarget _, string _, CancellationToken token) =>
            {
                started.TrySetResult();
                return pending.Task.WaitAsync(token);
            });
        return started.Task;
    }
}
