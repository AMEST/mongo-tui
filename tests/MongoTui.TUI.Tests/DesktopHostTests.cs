using System.Net.Sockets;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.DependencyInjection;
using MongoTui.Application.Abstractions.Persistence;
using MongoTui.TUI.Bootstrap;
using MongoTui.Web.Bootstrap;

namespace MongoTui.TUI.Tests;

public sealed class DesktopHostTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_StopServer_When_WindowClosesOrFails(bool windowFails)
    {
        var host = new DesktopHost(new WebHost());
        var settings = A.Fake<ISettingsStore>();
        A.CallTo(() => settings.GetAllAsync(A<CancellationToken>._))
            .Returns(new Dictionary<string, string>());
        Uri? launchUrl = null;
        var stopped = false;
        var failure = new InvalidOperationException("Window initialization failed.");

        var error = Record.Exception(() => host.Run(services => services.AddSingleton(settings), (url, lifetime) =>
        {
            launchUrl = url;
            lifetime.ApplicationStopped.Register(() => stopped = true);
            if (windowFails) throw failure;
            return 0;
        }));

        error.Should().BeSameAs(windowFails ? failure : null);
        stopped.Should().BeTrue();
        launchUrl!.Host.Should().Be("127.0.0.1");
        launchUrl.Port.Should().BeGreaterThan(0);
        launchUrl.Fragment.Should().MatchRegex("^#launch=[A-F0-9]{64}$");
        using var client = new TcpClient();
        var reconnect = () => client.ConnectAsync(launchUrl.Host, launchUrl.Port);
        await reconnect.Should().ThrowAsync<SocketException>();
    }
}
