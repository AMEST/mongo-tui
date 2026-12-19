using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "mongo-tui.exe" : "mongo-tui");
try
{
    if (OperatingSystem.IsWindows())
    {
        using var child = Process.Start(new ProcessStartInfo(executable)
        {
            ArgumentList = { "ui" },
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Could not start mongo-tui.");
        child.WaitForExit();
        return child.ExitCode;
    }

    // Keep the launcher's process identity, including when Finder opened the application bundle.
    Exec(executable, [executable, "ui", null]);
    throw new Win32Exception(Marshal.GetLastPInvokeError());
}
catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
{
    await Console.Error.WriteLineAsync(exception.Message);
    return 1;
}

[DllImport("libc", EntryPoint = "execv", SetLastError = true)]
static extern int Exec([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
    [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] arguments);
