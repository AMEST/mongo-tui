using AwesomeAssertions;
using FakeItEasy;
using MongoTui.Application.Abstractions.Mongo;
using MongoTui.Application.Models;
using MongoTui.Application.Services;
using MongoTui.Domain.Diagnostics;
using MongoTui.Domain.Exceptions;

namespace MongoTui.Application.Tests.Diagnostics;

public sealed class ProfilerServiceTests
{
    private readonly IMongoDiagnosticsGateway _gateway = A.Fake<IMongoDiagnosticsGateway>();
    private readonly MongoConnectionTarget _target = new("mongodb://localhost");
    private readonly ProfilerState _off = new("shop", ProfilingLevel.Off, new(), null, true, null);
    [Fact]
    public async Task ShouldThrow_BeforeChangingServer_WhenAllWasNotConfirmed()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);

        var act = () => service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All, new()), CancellationToken.None);

        await act.Should().ThrowAsync<DiagnosticsException>();
        A.CallTo(() => _gateway.SetProfilerLevelAsync(A<MongoConnectionTarget>._, A<string>._, A<ProfilingLevel>._,
            A<ProfilerOptions>._, A<ProfilerFilterAction>._, A<CancellationToken>._)).MustNotHaveHappened();
    }
    [Fact]
    public async Task Should_KeepSuccessfulDatabase_WhenAnotherDatabaseFails()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._))
            .ReturnsNextFromSequence(_off, _off with { Level = ProfilingLevel.Slow });
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "denied", A<CancellationToken>._)).ThrowsAsync(new DiagnosticsException("Diagnostics.Error.Unauthorized"));

        var results = await service.ApplyProfilerAsync(_target, new(["shop", "denied"], ProfilingLevel.Slow, new()), CancellationToken.None);

        results[0].Actual!.Level.Should().Be(ProfilingLevel.Slow);
        results[1].Error.Should().Be("Diagnostics.Error.Unauthorized");
        service.Leases.Should().ContainSingle();
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RestoreOnlyOwnedState_WhenLeaseExpires(bool changedElsewhere)
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var applied = _off with { Level = ProfilingLevel.All };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).ReturnsNextFromSequence(_off, applied);
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All, new(), ConfirmAll: true), CancellationToken.None);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).Returns(changedElsewhere ? _off : applied);

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        var call = A.CallTo(() => _gateway.RestoreProfilerAsync(_target, _off, _off.Options, true, A<CancellationToken>._));
        if (changedElsewhere) call.MustNotHaveHappened(); else call.MustHaveHappenedOnceExactly();
        service.Leases.Should().BeEmpty();
    }

    [Fact]
    public async Task Should_RefreshActualState_WhenProfilerChangesExternally()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).Returns(_off);
        await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).Returns(_off with { Level = ProfilingLevel.All });

        await service.RefreshKnownProfilerStatesAsync(CancellationToken.None);

        service.States(_target).Should().ContainSingle().Which.Level.Should().Be(ProfilingLevel.All);
        service.Leases.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Should_KeepNewerState_WhenBackgroundRefreshFinishesLate(bool failed, bool sameSettings)
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var pending = new TaskCompletionSource<ProfilerState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = sameSettings ? _off : _off with { Level = ProfilingLevel.All };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._))
            .ReturnsNextFromSequence(Task.FromResult(active), pending.Task, Task.FromResult(_off));
        await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None);
        var refresh = service.RefreshKnownProfilerStatesAsync(CancellationToken.None);
        await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None);

        if (failed) pending.SetException(new IOException());
        else pending.SetResult(_off with { Level = ProfilingLevel.Slow });
        await refresh;

        service.States(_target).Should().ContainSingle().Which.Should().Be(_off);
    }

    [Fact]
    public async Task Should_AttemptEveryRestore_WhenOneDatabaseFailsDuringDisconnect()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var states = new Dictionary<string, ProfilerState> { ["shop"] = _off, ["orders"] = _off with { Database = "orders" } };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, A<string>._, A<CancellationToken>._))
            .ReturnsLazily((MongoConnectionTarget _, string database, CancellationToken _) => states[database]);
        A.CallTo(() => _gateway.SetProfilerLevelAsync(_target, A<string>._, ProfilingLevel.All, A<ProfilerOptions>._,
            A<ProfilerFilterAction>._, A<CancellationToken>._)).Invokes((MongoConnectionTarget _, string database,
                ProfilingLevel _, ProfilerOptions _, ProfilerFilterAction _, CancellationToken _) => states[database] = states[database] with { Level = ProfilingLevel.All });
        await service.ApplyProfilerAsync(_target, new(["shop", "orders"], ProfilingLevel.All, new(), ConfirmAll: true), CancellationToken.None);
        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, A<ProfilerState>.That.Matches(state => state.Database == "shop"),
                A<ProfilerOptions?>._, true, A<CancellationToken>._))
            .ThrowsAsync(new DiagnosticsException("Diagnostics.Error.Unauthorized"));

        var act = () => service.DisconnectAsync(_target, CancellationToken.None);

        await act.Should().ThrowAsync<DiagnosticsException>();
        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, A<ProfilerState>.That.Matches(state => state.Database == "orders"),
                A<ProfilerOptions?>._, true, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        service.Leases.Should().BeEmpty(); service.States(_target).Should().BeEmpty();
    }

    [Fact]
    public async Task Should_RestoreEveryDatabase_WhenAnotherOwnedScopeChangedGlobalThreshold()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var states = ConfigureGlobalProfiler();
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow, new() { SlowMs = 250 }), CancellationToken.None);
        await service.ApplyProfilerAsync(_target, new(["orders"], ProfilingLevel.Slow, new() { SlowMs = 500 }), CancellationToken.None);

        await service.DisconnectAsync(_target, CancellationToken.None);

        states.Values.Should().OnlyContain(state => state.Level == ProfilingLevel.Off);
        (await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None)).Options.SlowMs.Should().Be(100);
        service.Leases.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_KeepRemainingGlobalOptions_WhenOneProfilerLeaseIsRestored(bool newerScopeIsTemporary)
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var states = ConfigureGlobalProfiler();
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All,
            new() { SlowMs = 20, SampleRate = .2 }, ConfirmAll: true), CancellationToken.None);
        await service.ApplyProfilerAsync(_target, new(["orders"], ProfilingLevel.Slow,
            new() { SlowMs = 50, SampleRate = .5 }, RestoreOnExit: newerScopeIsTemporary, AutoDisableMinutes: 0), CancellationToken.None);
        var lease = service.Leases.Single(item => item.Database == (newerScopeIsTemporary ? "orders" : "shop"));

        await service.RestoreAsync(lease, CancellationToken.None);

        var remaining = newerScopeIsTemporary ? "shop" : "orders";
        var actual = await service.GetProfilerStateAsync(_target, remaining, CancellationToken.None);
        actual.Options.SlowMs.Should().Be(newerScopeIsTemporary ? 20 : 50);
        actual.Options.SampleRate.Should().Be(newerScopeIsTemporary ? .2 : .5);
        states[lease.Database].Level.Should().Be(ProfilingLevel.Off);
        states[remaining].Level.Should().Be(newerScopeIsTemporary ? ProfilingLevel.All : ProfilingLevel.Slow);
    }

    [Fact]
    public async Task Should_RestorePermanentLevel_WhenTemporaryModeReplacesItInSameDatabase()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        ConfigureGlobalProfiler();
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow,
            new() { SlowMs = 50 }, RestoreOnExit: false, AutoDisableMinutes: 0), CancellationToken.None);
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All,
            new() { SlowMs = 20 }, ConfirmAll: true), CancellationToken.None);

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        var actual = await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None);
        actual.Level.Should().Be(ProfilingLevel.Slow);
        actual.Options.SlowMs.Should().Be(50);
    }

    [Fact]
    public async Task Should_PreserveGlobalOptions_WhenTheyWereChangedExternally()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var options = new ProfilerOptions { SlowMs = 50 };
        var applied = _off with { Level = ProfilingLevel.Slow, Options = options };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).ReturnsNextFromSequence(_off, applied);
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow, options), CancellationToken.None);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._))
            .Returns(applied with { Options = options with { SlowMs = 75 } });

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, _off, null, true, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task Should_KeepExistingLease_WhenReplacementIsRejected()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        ConfigureGlobalProfiler();
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All,
            new() { SlowMs = 20 }, ConfirmAll: true), CancellationToken.None);
        var lease = service.Leases.Single();
        A.CallTo(() => _gateway.SetProfilerLevelAsync(_target, "shop", ProfilingLevel.Slow, A<ProfilerOptions>._,
            A<ProfilerFilterAction>._, A<CancellationToken>._)).ThrowsAsync(new DiagnosticsException("Diagnostics.Error.Command"));

        var results = await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow,
            new() { SlowMs = 50 }, RestoreOnExit: false, AutoDisableMinutes: 0), CancellationToken.None);

        results.Should().ContainSingle(result => result.Error == "Diagnostics.Error.Command");
        service.Leases.Should().Equal(lease);
    }

    [Fact]
    public async Task Should_RestoreOriginalSettings_WhenReadbackOfAcknowledgedReplacementFails()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        var states = ConfigureGlobalProfiler();
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow,
            new() { SlowMs = 250, SampleRate = .5 }), CancellationToken.None);
        using var request = new CancellationTokenSource();
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", request.Token))
            .ReturnsNextFromSequence(Task.FromResult(states["shop"]), Task.FromException<ProfilerState>(new IOException()));
        var results = await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All,
            new() { SlowMs = 50, SampleRate = .2 }, ConfirmAll: true), request.Token);

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        results.Should().ContainSingle(result => result.Error == "Diagnostics.Error.Command");
        var restored = await service.GetProfilerStateAsync(_target, "shop", CancellationToken.None);
        restored.Should().Be(_off);
        service.Leases.Should().BeEmpty();
    }

    [Fact]
    public async Task Should_KeepRestoration_WhenFormClosesBeforeWriteReply()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        using var form = new CancellationTokenSource();
        var actual = _off;
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).ReturnsLazily(() => actual);
        A.CallTo(() => _gateway.SetProfilerLevelAsync(_target, "shop", ProfilingLevel.All, A<ProfilerOptions>._,
            ProfilerFilterAction.Preserve, A<CancellationToken>._)).ReturnsLazily((MongoConnectionTarget _, string _, ProfilingLevel _,
                ProfilerOptions options, ProfilerFilterAction _, CancellationToken token) =>
            {
                actual = _off with { Level = ProfilingLevel.All, Options = options };
                written.SetResult();
                return acknowledged.Task.WaitAsync(token);
            });
        var apply = service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All, new() { SlowMs = 25 }, ConfirmAll: true), form.Token);
        await written.Task.WaitAsync(TimeSpan.FromSeconds(2));
        form.Cancel();
        acknowledged.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply);

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, _off, _off.Options, true, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        service.Leases.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{ ns: { $eq: 'shop.orders' } }", true)]
    [InlineData("{ ns: { $eq: 'shop.audit' } }", false)]
    public async Task Should_RestoreOwnedFields_WhenReadbackOfAcknowledgedFilterIsCanceled(string filter, bool restoreFilter)
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        using var request = new CancellationTokenSource();
        var options = new ProfilerOptions { SlowMs = 50, SampleRate = .2, FilterJson = "{ ns: 'shop.orders' }" };
        var actual = _off with { Level = ProfilingLevel.All, Options = options with { FilterJson = filter } };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._)).Returns(actual);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", request.Token)).ReturnsLazily(() =>
        {
            request.Cancel();
            return Task.FromCanceled<ProfilerState>(request.Token);
        });
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", request.Token)).Returns(_off).Once();
        var apply = () => service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.All, options,
            ConfirmAll: true, FilterAction: ProfilerFilterAction.Replace), request.Token);
        await apply.Should().ThrowAsync<OperationCanceledException>();

        await service.RestoreAsync(service.Leases.Single(), CancellationToken.None);

        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, _off, _off.Options, restoreFilter, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        service.Leases.Should().BeEmpty();
    }

    private Dictionary<string, ProfilerState> ConfigureGlobalProfiler()
    {
        var global = new ProfilerOptions();
        var states = new Dictionary<string, ProfilerState> { ["shop"] = _off, ["orders"] = _off with { Database = "orders" } };
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, A<string>._, A<CancellationToken>._))
            .ReturnsLazily((MongoConnectionTarget _, string database, CancellationToken _) => states[database] with { Options = global });
        A.CallTo(() => _gateway.SetProfilerLevelAsync(_target, A<string>._, A<ProfilingLevel>._, A<ProfilerOptions>._,
            A<ProfilerFilterAction>._, A<CancellationToken>._)).Invokes((MongoConnectionTarget _, string database,
                ProfilingLevel level, ProfilerOptions options, ProfilerFilterAction _, CancellationToken _) =>
                { global = options; states[database] = states[database] with { Level = level, Options = options }; });
        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, A<ProfilerState>._, A<ProfilerOptions?>._, true, A<CancellationToken>._))
            .Invokes((MongoConnectionTarget _, ProfilerState state, ProfilerOptions? options, bool _, CancellationToken _) =>
                { global = options ?? global; states[state.Database] = state; });
        return states;
    }

    [Fact]
    public async Task Should_KeepServerSlowProfiler_WhenDisconnectRestorationIsDisabled()
    {
        var service = new DiagnosticsService(_gateway, TimeProvider.System);
        A.CallTo(() => _gateway.GetProfilerStateAsync(_target, "shop", A<CancellationToken>._))
            .ReturnsNextFromSequence(_off, _off with { Level = ProfilingLevel.Slow, Options = new() { SlowMs = 250 } });
        await service.ApplyProfilerAsync(_target, new(["shop"], ProfilingLevel.Slow, new() { SlowMs = 250 },
            RestoreOnExit: false, AutoDisableMinutes: 0), CancellationToken.None);
        service.Leases.Single().ExpiresAt.Should().BeNull();

        await service.DisconnectAsync(_target, CancellationToken.None);

        A.CallTo(() => _gateway.RestoreProfilerAsync(_target, A<ProfilerState>._, A<ProfilerOptions?>._, A<bool>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        service.Leases.Should().BeEmpty();
    }
}
