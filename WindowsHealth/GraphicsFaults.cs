using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record GraphicsFault(DateTime When);

    /// <summary>
    /// Blocages de la carte graphique sur 30 jours : erreurs du pilote (journal Système) et images mémoire
    /// « WATCHDOG » (journal Application). Un même blocage laisse souvent plusieurs traces : il est compté une fois.
    /// </summary>
    internal static class GraphicsFaults
    {
        private const int Days = 30;
        private const int MaximumReports = 3000;
        private static readonly TimeSpan SameFault = TimeSpan.FromMinutes(5);
        private static readonly string Recent = $"TimeCreated[timediff(@SystemTime) <= {(long)Days * 24 * 60 * 60 * 1000}]";

        public static List<GraphicsFault> Read() => Merge(DriverErrors().Concat(WatchdogReports()), DateTime.Now);

        internal static List<GraphicsFault> Merge(IEnumerable<DateTime> times, DateTime now)
        {
            var faults = new List<GraphicsFault>();
            DateTime last = DateTime.MinValue;
            foreach (DateTime when in times.Where(when => when >= now.AddDays(-Days) && when <= now.AddMinutes(1)).OrderBy(when => when))
            {
                if (when - last > SameFault) faults.Add(new GraphicsFault(when));
                last = when;
            }
            return faults;
        }

        private static IEnumerable<DateTime> DriverErrors()
        {
            string query = "*[System[(((Provider[@Name='nvlddmkm'] or Provider[@Name='amdkmdag'] or Provider[@Name='amdwddmg'])"
                + $" and (Level=1 or Level=2)) or (Provider[@Name='Display'] and EventID=4101)) and {Recent}]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            while (reader.ReadEvent() is { } record)
                using (record)
                    if (record.TimeCreated is { } when) yield return when;
        }

        private static IEnumerable<DateTime> WatchdogReports()
        {
            // 141 et 117 : le moteur graphique ou son pilote n'a pas répondu à temps.
            string query = $"*[System[Provider[@Name='Windows Error Reporting'] and EventID=1001 and {Recent}]"
                + " and EventData[Data='LiveKernelEvent'] and EventData[Data='141' or Data='117']]";
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int read = 0; read < MaximumReports && reader.ReadEvent() is { } record; read++)
            {
                using (record)
                {
                    string text = string.Join("\n", record.Properties.Select(property => property.Value?.ToString()));
                    string dump = WerDumpName.Find(text);
                    if (dump.Length > 0 && seen.Add(dump) && WerDumpName.TryGetTime(dump, out DateTime when, out bool hasTime) && hasTime)
                        yield return when;
                }
            }
        }
    }
}
