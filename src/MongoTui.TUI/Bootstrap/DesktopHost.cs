using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using MongoTui.Web.Bootstrap;
using WebHost = MongoTui.Web.Bootstrap.WebHost;

namespace MongoTui.TUI.Bootstrap;

internal sealed class DesktopHost(WebHost webHost)
{
    public int Run(Action<IServiceCollection> configure, Func<Uri, IHostApplicationLifetime, int> runWindow)
    {
        var app = webHost.Build(new WebOptions(Port: 0) { IsDesktop = true }, configure);
        try
        {
            // Cocoa requires its event loop on the process's main thread.
            var launchUrl = webHost.StartAsync(app, CancellationToken.None).GetAwaiter().GetResult();
            return runWindow(launchUrl, app.Lifetime);
        }
        finally
        {
            StopAsync(app).GetAwaiter().GetResult();
        }
    }

    private async Task StopAsync(WebApplication app)
    {
        try { await app.StopAsync().ConfigureAwait(false); }
        finally { await app.DisposeAsync().ConfigureAwait(false); }
    }
}
