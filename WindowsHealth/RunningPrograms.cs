using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record RunningProgram(string Name, string Folder, long MemoryBytes, int Processes, bool HasWindow);

    /// <summary>Programmes ouverts hors Windows, regroupés par dossier d'installation.</summary>
    internal static class RunningPrograms
    {
        private const int QueryLimitedInformation = 0x1000;
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

        public static List<RunningProgram> Read()
        {
            var processes = new List<(string Path, long Memory, bool Window)>();
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        string path = ImagePath(process.Id);
                        if (path.Length == 0 || path.StartsWith(Windows, StringComparison.OrdinalIgnoreCase)
                            || process.Id == Environment.ProcessId) continue;
                        processes.Add((path, process.PrivateMemorySize64, process.MainWindowHandle != IntPtr.Zero));
                    }
                    catch (InvalidOperationException) { /* fermé pendant la lecture */ }
                    catch (System.ComponentModel.Win32Exception) { /* processus protégé */ }
                }
            }
            return processes
                .GroupBy(process => InstallFolder(process.Path), StringComparer.OrdinalIgnoreCase)
                .Select(group => new RunningProgram(Path.GetFileName(group.Key.TrimEnd('\\')), group.Key,
                    group.Sum(process => process.Memory), group.Count(), group.Any(process => process.Window)))
                .OrderByDescending(program => program.MemoryBytes)
                .ToList();
        }

        /// <summary>Premier dossier propre au logiciel : « Program Files\LGHUB », « AppData\Local\Discord ».</summary>
        internal static string InstallFolder(string path)
        {
            string[] parts = path.Split('\\');
            int depth = 3;   // hors emplacements connus : « D:\\Jeux\\Titre »
            for (int i = 1; i < parts.Length - 1; i++)
            {
                string part = parts[i].ToLowerInvariant();
                if (part is "program files" or "program files (x86)" or "programdata" or "windowsapps"
                    or "local" or "roaming" or "locallow" or "programs" or "common files" or "microsoft" or "desktop") depth = i + 2;
            }
            return string.Join('\\', parts.Take(Math.Clamp(depth, 1, parts.Length - 1))) + "\\";
        }

        private static string ImagePath(int processId)
        {
            IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return "";
            try
            {
                var buffer = new StringBuilder(1024);
                int length = buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref length) ? buffer.ToString() : "";
            }
            finally { CloseHandle(handle); }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(int access, bool inherit, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
