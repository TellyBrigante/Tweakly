using System;
using System.Collections.Generic;
using System.Linq;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Avancement des corrections : <see cref="Result"/> est nul tant que celle-ci n'est pas terminée.</summary>
    internal sealed record FixProgress(int Index, int Total, string Target, HealthFixResult? Result);

    /// <summary>Applique les corrections choisies une par une. Un échec n'empêche pas les suivantes.</summary>
    internal static class HealthFixer
    {
        public static List<HealthFixResult> Apply(IEnumerable<HealthFinding> selection, UndoJournal journal, Action<FixProgress>? progress = null)
        {
            // Le point de restauration passe en premier : il doit capturer l'état d'avant.
            HealthFix[] fixes = selection.Where(finding => finding.Fix != null).Select(finding => finding.Fix!)
                .OrderBy(fix => fix.Kind == FixKind.Protect ? 0 : 1).ToArray();
            var results = new List<HealthFixResult>();
            foreach (HealthFix fix in fixes)
            {
                int index = results.Count + 1;
                progress?.Invoke(new FixProgress(index, fixes.Length, fix.Target, null));
                HealthFixResult result;
                try
                {
                    result = fix.Apply();
                    if (result.Undo != null) Record(result.Undo, journal);
                }
                catch (Exception ex)
                {
                    AppLog.Error($"État de Windows : {fix.Target}", ex);
                    result = new HealthFixResult(false, $"{fix.Target} : échec ({ex.Message})");
                }
                results.Add(result);
                progress?.Invoke(new FixProgress(index, fixes.Length, fix.Target, result));
            }
            return results;
        }

        /// <summary>Un changement qui ne peut pas être noté ne pourrait plus être annulé : il est aussitôt défait.</summary>
        private static void Record(UndoEntry entry, UndoJournal journal)
        {
            try { journal.Add(entry); }
            catch
            {
                RestoreSetting(entry);
                throw;
            }
        }

        private static void RestoreSetting(UndoEntry entry)
        {
            if (entry.Kind == ServiceEntries.UndoKind) ServiceEntries.Restore(entry);
            else StartupEntries.Restore(entry);
        }

        /// <summary>Remet le réglage d'avant, puis retire l'entrée du journal seulement si Windows l'a conservé.</summary>
        public static HealthFixResult Restore(UndoEntry entry, UndoJournal journal)
        {
            try
            {
                RestoreSetting(entry);
                journal.Remove(entry);
                return new HealthFixResult(true, $"{entry.Label} : réactivé");
            }
            catch (Exception ex)
            {
                AppLog.Error($"État de Windows : réactivation de {entry.Label}", ex);
                return new HealthFixResult(false, $"{entry.Label} : réactivation impossible ({ex.Message})");
            }
        }

        /// <summary>« 9 corrections faites, 1 échec, 3,3 Go libérés ».</summary>
        internal static string Summarize(IReadOnlyCollection<HealthFixResult> results)
        {
            int done = results.Count(result => result.Success), failed = results.Count - done;
            long freed = results.Sum(result => result.FreedBytes);
            var parts = new List<string>();
            if (done > 0) parts.Add(HealthText.Plural(done, "action réussie", "actions réussies"));
            if (failed > 0) parts.Add(HealthText.Plural(failed, "échec", "échecs"));
            if (freed > 0) parts.Add(HealthText.Size(freed) + " libérés");
            return string.Join(", ", parts);
        }
    }
}
