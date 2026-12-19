using System;
using System.Runtime.InteropServices;

namespace QDM.Platform.Unix
{
    /// <summary>Creates the right platform for the running system.</summary>
    public static class UnixPlatform
    {
        public static IPlatform Create(string dataDir, Action<string> log)
        {
            if (OperatingSystem.IsMacOS()) return new MacPlatform(dataDir, log);
            return new LinuxPlatform(dataDir, log);
        }

        internal static bool Arm => RuntimeInformation.OSArchitecture == Architecture.Arm64;
    }
}
