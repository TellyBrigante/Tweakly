using System;
using System.Runtime.InteropServices;

namespace Optimisation_Tool.WindowsHealth
{
    internal enum ComponentStoreState { Healthy = 0, Repairable = 1, NonRepairable = 2 }

    /// <summary>
    /// État du magasin de composants (équivalent de « DISM /CheckHealth ») lu par l'API officielle :
    /// quelques secondes, aucune écriture, et une réponse indépendante de la langue de Windows.
    /// </summary>
    internal static class ComponentStoreHealth
    {
        private const string OnlineImage = "DISM_{53BFAE52-B167-4E2F-A258-0A37B57FF845}";
        private const int LogErrorsOnly = 0;

        public static ComponentStoreState Read()
        {
            Marshal.ThrowExceptionForHR(DismInitialize(LogErrorsOnly, null, null));
            try
            {
                Marshal.ThrowExceptionForHR(DismOpenSession(OnlineImage, null, null, out uint session));
                try
                {
                    Marshal.ThrowExceptionForHR(DismCheckImageHealth(
                        session, false, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out ComponentStoreState state));
                    return state;
                }
                finally { _ = DismCloseSession(session); }
            }
            finally { _ = DismShutdown(); }
        }

        [DllImport("dismapi.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DismInitialize(int logLevel, string? logFile, string? scratchDirectory);

        [DllImport("dismapi.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DismOpenSession(string image, string? windowsDirectory, string? systemDrive, out uint session);

        [DllImport("dismapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DismCheckImageHealth(uint session, [MarshalAs(UnmanagedType.Bool)] bool scan,
            IntPtr cancelEvent, IntPtr progress, IntPtr userData, out ComponentStoreState state);

        [DllImport("dismapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DismCloseSession(uint session);

        [DllImport("dismapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DismShutdown();
    }
}
