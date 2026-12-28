using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Whether the PC's system has light or dark colors for apps. It's looked at now and then on a thread of its own, as it can
    /// take a program to find out.
    /// </summary>
    public static class SystemTheme
    {
        private const string WindowsKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        private static readonly TimeSpan WindowsInterval = TimeSpan.FromSeconds(2);

        // these start a program for it
        private static readonly TimeSpan OtherInterval = TimeSpan.FromSeconds(30);

        private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(2);

        // the first one is waited for: what's drawn first is right then
        private static volatile bool isLight = Read();

        static SystemTheme()
        {
            new Thread(Watch) { Name = "System theme", IsBackground = true }.Start();
        }

        public static bool IsLight => isLight;

        private static void Watch()
        {
            while (true)
            {
                Thread.Sleep(OperatingSystem.IsWindows() ? WindowsInterval : OtherInterval);

                isLight = Read();
            }
        }

        private static bool Read()
        {
            if (OperatingSystem.IsWindows())
            {
                return Registry.GetValue(WindowsKey, "AppsUseLightTheme", null) is int and not 0;
            }

            // there's no such setting while it's light
            if (OperatingSystem.IsMacOS())
            {
                return !Run("defaults", "read -g AppleInterfaceStyle").Contains("Dark");
            }

            // desktops without it stay dark, as the app was before
            return Run("gsettings", "get org.gnome.desktop.interface color-scheme") is { Length: > 0 } scheme && !scheme.Contains("dark");
        }

        /// <summary>What a program says, or nothing if it isn't there.</summary>
        private static string Run(string program, string arguments)
        {
            try
            {
                using Process process = Process.Start(new ProcessStartInfo(program, arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                })!;

                if (!process.WaitForExit(MaxTime))
                {
                    process.Kill();

                    return "";
                }

                return process.StandardOutput.ReadToEnd();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                return "";
            }
        }
    }
}
