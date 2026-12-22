using System.Diagnostics;

namespace Veuz.Server.Hosting;

/// <summary>
/// Opens the local loopback workbench URL in the user's default browser without invoking a shell.
/// </summary>
internal static class BrowserLauncher
{
    public static void TryOpen(Uri url, ILogger logger)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                return;
            }

            var command = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            var startInfo = new ProcessStartInfo(command)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(url.AbsoluteUri);
            using var launcher = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning("Could not open browser automatically for {Url}: {Message}", url, ex.Message);
        }
    }
}
