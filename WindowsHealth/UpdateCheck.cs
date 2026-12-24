using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record WindowsUpdateStatus(IReadOnlyList<string> Important, int DefinitionUpdates, int Optional);

    /// <summary>Demande à Windows Update la liste réelle des mises à jour manquantes, sans rien installer.</summary>
    internal static class UpdateCheck
    {
        public const string FindingId = "updates";
        public const string Name = "mises à jour de Windows";
        private const string DefinitionUpdates = "e0789628-ce08-4437-be74-2495b842f43b";
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        public static WindowsUpdateStatus Read()
        {
            WindowsUpdateStatus? status = null;
            Exception? failure = null;
            // L'appel COM ne s'annule pas : un fil dédié évite de bloquer le bilan si Windows Update ne répond plus.
            var thread = new Thread(() =>
            {
                try { status = Search(); }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true, Name = "Tweakly-WindowsUpdate" };
            thread.Start();
            if (!thread.Join(Limit)) throw new TimeoutException("Windows Update n'a pas répondu en 60 secondes.");
            if (failure != null) throw new InvalidOperationException("Windows Update : " + failure.Message, failure);
            return status!;
        }

        public static IEnumerable<HealthFinding> Describe(WindowsUpdateStatus status)
        {
            if (status.Important.Count == 0)
            {
                yield return new HealthFinding(FindingId, HealthLevel.Ok, "Mises à jour de Windows", "");
                yield break;
            }
            yield return new HealthFinding(FindingId, HealthLevel.Advice,
                HealthText.Plural(status.Important.Count, "mise à jour Windows à installer", "mises à jour Windows à installer"),
                string.Join(" · ", status.Important.Take(3)) + (status.Important.Count > 3 ? "…" : ""))
            {
                HowTo = "Ouvre Windows Update, lance le téléchargement et l'installation, puis redémarre si Windows le demande.",
                OpenTarget = "ms-settings:windowsupdate", OpenLabel = "Windows Update",
            };
        }

        private static WindowsUpdateStatus Search()
        {
            object session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", throwOnError: true)!)!;
            try
            {
                dynamic result = ((dynamic)session).CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0");
                var important = new List<string>();
                int definitions = 0, optional = 0;
                foreach (dynamic update in result.Updates)
                {
                    if (IsDefinition(update)) definitions++;
                    else if ((bool)update.BrowseOnly) optional++;
                    else important.Add((string)update.Title);
                }
                return new WindowsUpdateStatus(important, definitions, optional);
            }
            finally
            {
                Marshal.FinalReleaseComObject(session);
            }
        }

        /// <summary>Les signatures antivirus arrivent plusieurs fois par jour : ce n'est pas un retard.</summary>
        private static bool IsDefinition(dynamic update)
        {
            foreach (dynamic category in update.Categories)
                if (string.Equals((string)category.CategoryID, DefinitionUpdates, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
