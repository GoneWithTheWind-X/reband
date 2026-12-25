using System;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("Reband")]
[assembly: AssemblyProduct("Reband")]
[assembly: AssemblyDescription("Puts MediaTek Wi-Fi back on 5 GHz after the driver drops the handshake")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace Reband
{
    static class AppInfo
    {
        public const string Name = "Reband";
        public const string Version = "0.1.0";
        // Project page shown in the menu and in "Installed apps". Empty = hidden.
        public const string RepoUrl = "https://github.com/GoneWithTheWind-X/reband";

        public static string ExePath { get { return Assembly.GetExecutingAssembly().Location; } }

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name); }
        }

        public static string InstalledExe { get { return Path.Combine(InstallDir, Name + ".exe"); } }

        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name); }
        }

        public static bool RunningInstalled
        {
            get { return string.Equals(Path.GetFullPath(ExePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }
    }
}
