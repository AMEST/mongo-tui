using System.Text.Encodings.Web;
using AwesomeAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoTui.Application.Localization;
using MongoTui.Web.Components;
using MongoTui.Web.Localization;

namespace MongoTui.Web.Tests;

public sealed class WorkbenchTests
{
    [Theory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("ru", false)]
    [InlineData("ru", true)]
    public async Task Should_ShowSignOutOnlyInBrowser_WhenWorkbenchIsUnlocked(string language, bool isDesktop)
    {
        await using var host = await WebHostFixture.StartAsync(isDesktop: isDesktop);
        await host.Store.SetAsync("ui.language", language, CancellationToken.None);
        await host.AuthenticateAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var localizer = services.GetRequiredService<WebText>();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Workbench>()).ToHtmlString());

        html.Should().Contain(TitleFor(LocalizationKeys.App.Theme));
        html.Contains(TitleFor(LocalizationKeys.WebAuth.SignOut), StringComparison.Ordinal).Should().Be(!isDesktop);

        string TitleFor(string key) => $"title=\"{HtmlEncoder.Default.Encode(localizer[key])}\"";
    }
}
