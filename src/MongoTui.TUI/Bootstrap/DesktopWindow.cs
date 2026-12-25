using Microsoft.Extensions.Hosting;
using MongoTui.Application.Localization;
using MongoTui.TUI.Localization;
using Photino.NET;

namespace MongoTui.TUI.Bootstrap;

internal sealed class DesktopWindow(string profileDirectory)
{
    public int Run(Uri launchUrl, IHostApplicationLifetime lifetime)
    {
        var application = new PhotinoApplication()
            .SetShutdownMode(PhotinoShutdownMode.OnMainWindowClose)
            .SetNotificationsEnabled(false);
        var window = new PhotinoWindow()
            .SetLogVerbosity(0)
            .SetTitle(new ResxLocalizer().Get(LocalizationKeys.App.Title))
            .SetSize(1280, 800)
            .SetDevToolsEnabled(false)
            .RegisterNavigationStartingHandler((_, args) =>
                args.Cancel = Uri.Compare(launchUrl, args.Uri, UriComponents.SchemeAndServer,
                    UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) != 0);

        if (OperatingSystem.IsWindows())
        {
            window.SetIconFile(Path.Combine(AppContext.BaseDirectory, "mango-tui.ico"));
            window.SetUserDataFolder(profileDirectory);
        }
        else if (OperatingSystem.IsLinux())
            window.SetIconFile(Path.Combine(AppContext.BaseDirectory, "mango-tui-256.png"));

        using var stopping = lifetime.ApplicationStopping.Register(() =>
            application.Dispatcher.BeginInvoke(() => application.Shutdown()));
        return application.Run(window.Load(launchUrl.AbsoluteUri));
    }
}
