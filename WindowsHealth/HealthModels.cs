using System;
using System.Collections.Generic;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Gravité d'un constat, du plus au moins urgent.</summary>
    internal enum HealthLevel
    {
        Critical,   // à traiter
        Advice,     // à corriger, sans urgence
        Optional,   // dépend de l'usage : à l'utilisateur de décider
        Info,       // simple information
        Ok,         // contrôle réussi
    }

    /// <summary>Un constat du bilan. <see cref="Fix"/> est nul quand Tweakly ne sait pas corriger lui-même.</summary>
    internal sealed record HealthFinding(string Id, HealthLevel Level, string Title, string Detail)
    {
        public HealthArea Area { get; init; }
        /// <summary>
        /// Ce que fera la correction ou, si Tweakly ne peut pas la faire, la marche à suivre (une étape par ligne).
        /// </summary>
        public string HowTo { get; init; } = "";
        /// <summary>Mesure affichée à droite (« 74 s », « 1,2 Go »…).</summary>
        public string Measure { get; init; } = "";
        /// <summary>Résultat court affiché dans la tuile du domaine.</summary>
        public string Figure { get; init; } = "";
        /// <summary>Origine de la mesure, affichée au survol.</summary>
        public string MeasureHint { get; init; } = "";
        public HealthFix? Fix { get; init; }
        /// <summary>« page:Tag » pour une page de Tweakly, sinon une adresse ou un outil Windows.</summary>
        public string OpenTarget { get; init; } = "";
        public string OpenLabel { get; init; } = "Ouvrir";
        /// <summary>Taille récupérable, pour le total des fichiers inutiles.</summary>
        public long ReclaimableBytes { get; init; }
    }

    internal enum FixKind { Startup, Protect, Delete }

    /// <summary>Une correction exécutable. Elle relit toujours l'état réel avant d'annoncer un succès.</summary>
    internal sealed record HealthFix(string Target, bool Recommended, FixKind Kind, Func<HealthFixResult> Apply);

    internal sealed record HealthFixResult(bool Success, string Message, long FreedBytes = 0, UndoEntry? Undo = null);

    /// <summary>Un contrôle qui n'a pas pu être mené : affiché, jamais assimilé à « tout va bien ».</summary>
    internal sealed record MissedCheck(HealthArea Area, string Name);

    /// <summary>Réponse de Windows Update, qui peut arriver bien après le reste du bilan.</summary>
    internal sealed record UpdateReading(WindowsUpdateStatus? Status)
    {
        public static readonly UpdateReading Pending = new((WindowsUpdateStatus?)null);
        public static UpdateReading Failed() => new((WindowsUpdateStatus?)null) { IsFailure = true };
        public bool IsFailure { get; init; }
    }

    internal sealed record HealthReport
    {
        public DateTime CheckedAt { get; init; } = DateTime.Now;
        public IReadOnlyList<HealthFinding> Findings { get; init; } = Array.Empty<HealthFinding>();
        public IReadOnlyList<MissedCheck> Unavailable { get; init; } = Array.Empty<MissedCheck>();
        /// <summary>Durée moyenne du démarrage, vide si Windows ne l'a pas mesurée.</summary>
        public string BootTime { get; init; } = "";
        public int StartupPrograms { get; init; }
        public UpdateReading Updates { get; init; } = UpdateReading.Pending;
        /// <summary>Durée de chaque contrôle, pour repérer ce qui ralentit l'analyse.</summary>
        public IReadOnlyList<(string Name, double Seconds)> Durations { get; init; } = Array.Empty<(string, double)>();

        public int CriticalCount => Findings.Count(finding => finding.Level == HealthLevel.Critical);
        public int AdviceCount => Findings.Count(finding => finding.Level == HealthLevel.Advice);
        public long ReclaimableBytes => Findings.Sum(finding => finding.ReclaimableBytes);

        /// <summary>Le même bilan, complété par la réponse de Windows Update.</summary>
        public HealthReport With(UpdateReading reading)
        {
            IEnumerable<HealthFinding> others = Findings.Where(finding => finding.Id != UpdateCheck.FindingId);
            IEnumerable<HealthFinding> updates = reading.Status == null ? Array.Empty<HealthFinding>()
                : UpdateCheck.Describe(reading.Status).Select(finding => finding with { Area = HealthArea.Updates });
            IEnumerable<MissedCheck> missed = Unavailable.Where(check => check.Name != UpdateCheck.Name);
            return this with
            {
                Updates = reading,
                Findings = updates.Concat(others).OrderBy(finding => finding.Level).ToList(),
                Unavailable = (reading.IsFailure ? missed.Append(new MissedCheck(HealthArea.Updates, UpdateCheck.Name)) : missed).ToList(),
            };
        }
    }

    internal static class HealthText
    {
        private static readonly System.Globalization.CultureInfo French = new("fr-FR");

        public static string Size(long bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.#", French) + " Go";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0", French) + " Mo";
            return Math.Max(0, bytes / 1024) + " Ko";
        }

        public static string Seconds(double seconds)
            => seconds.ToString(seconds < 10 ? "0.#" : "0", French) + " s";

        public static string Plural(int count, string singular, string plural)
            => $"{count} {(count > 1 ? plural : singular)}";
    }
}
