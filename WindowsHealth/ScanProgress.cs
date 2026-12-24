using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Avancement réel de l'analyse : contrôles terminés, contrôles en cours, domaines déjà vérifiés.</summary>
    internal sealed record ScanProgress(int Done, int Total, IReadOnlyList<string> Running, IReadOnlyCollection<HealthArea> PendingAreas)
    {
        public string Describe()
        {
            string count = HealthText.Plural(Done, "vérification", "vérifications") + $" sur {Total}";
            if (Running.Count == 0) return count;
            string names = string.Join(", ", Running.Take(2));
            return $"{count}. En cours : {names}{(Running.Count > 2 ? $" et {Running.Count - 2} autre{(Running.Count > 3 ? "s" : "")}" : "")}";
        }
    }

    /// <summary>Compte les contrôles terminés. Appelé depuis plusieurs fils à la fois.</summary>
    internal sealed class ScanTracker
    {
        private readonly IProgress<ScanProgress>? _progress;
        private readonly List<(string Name, HealthArea Area)> _running = new();
        private readonly List<(string Name, double Seconds)> _durations = new();
        private int _total;

        public ScanTracker(IProgress<ScanProgress>? progress) => _progress = progress;

        public IReadOnlyList<(string Name, double Seconds)> Durations
        {
            get { lock (_running) return _durations.OrderByDescending(item => item.Seconds).ToList(); }
        }

        public void Add(string name, HealthArea area)
        {
            lock (_running)
            {
                _total++;
                _running.Add((name, area));
            }
        }

        public void Finish(string name, HealthArea area, Stopwatch watch)
        {
            // Rapport envoyé sous verrou : l'interface ne voit jamais le compteur reculer.
            lock (_running)
            {
                _running.Remove((name, area));
                _durations.Add((name, watch.Elapsed.TotalSeconds));
                Report();
            }
        }

        public void Report()
        {
            lock (_running)
                _progress?.Report(new ScanProgress(_total - _running.Count, _total,
                    _running.Select(item => item.Name).ToList(), _running.Select(item => item.Area).ToHashSet()));
        }
    }
}
