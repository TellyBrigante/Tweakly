using System;
using System.Diagnostics;
using System.IO;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Ouvre la page de Tweakly, le réglage ou l'outil Windows lié à un constat.</summary>
    internal static class HealthLauncher
    {
        private const string PagePrefix = "page:";

        public static void Open(string target, Action<string>? navigate, Action<string>? log)
        {
            try
            {
                if (target.StartsWith(PagePrefix, StringComparison.Ordinal))
                {
                    navigate?.Invoke(target[PagePrefix.Length..]);
                    return;
                }

                // Toujours un chemin complet : Tweakly tourne en administrateur.
                ProcessStartInfo start =
                    target.StartsWith("shell:", StringComparison.Ordinal) || Directory.Exists(target)
                        ? new ProcessStartInfo(WindowsSystemTools.ExplorerPath, $"\"{target}\"")
                    : target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? new ProcessStartInfo(WindowsSystemTools.PathFor(target))
                        : new ProcessStartInfo(target);
                start.UseShellExecute = true;
                using Process? process = Process.Start(start);
            }
            catch (Exception ex)
            {
                AppLog.Error("État de Windows : ouverture de " + target, ex);
                log?.Invoke("État de Windows : ouverture impossible (" + ex.Message + ").");
            }
        }
    }
}
