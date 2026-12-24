using System;
using System.Collections.Generic;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Les six domaines contrôlés, dans l'ordre d'affichage.</summary>
    internal enum HealthArea { Updates, Startup, Stability, Protection, Junk, Disk }

    internal enum AreaState { Running, Checked, Ok, Look, Fix, Urgent, Unknown }

    /// <summary>Une tuile du bilan : ce qui est contrôlé, le résultat, et s'il faut agir.</summary>
    internal sealed record AreaSummary(HealthArea Area, AreaState State, string Figure);

    internal static class HealthAreas
    {
        public static readonly HealthArea[] All = Enum.GetValues<HealthArea>();

        public static string Title(HealthArea area) => area switch
        {
            HealthArea.Updates => "Mises à jour",
            HealthArea.Startup => "Démarrage",
            HealthArea.Stability => "Stabilité",
            HealthArea.Protection => "Protection",
            HealthArea.Junk => "Fichiers inutiles",
            _ => "Disque et arrière-plan",
        };

        /// <summary>Ce que Tweakly regarde dans ce domaine.</summary>
        public static string Scope(HealthArea area) => area switch
        {
            HealthArea.Updates => "Windows Update, redémarrage en attente",
            HealthArea.Startup => "Programmes, services et durée du démarrage",
            HealthArea.Stability => "Écrans bleus, coupures, carte graphique, fichiers système",
            HealthArea.Protection => "Antivirus, pare-feu, contrôle de compte, restauration",
            HealthArea.Junk => "Temporaires, rapports, restes de mises à jour, corbeille",
            _ => "Espace libre, dossiers à la racine, programmes sans fenêtre",
        };

        public static string Label(AreaState state) => state switch
        {
            AreaState.Running => "En cours",
            AreaState.Checked => "Vérifié",
            AreaState.Ok => "OK",
            AreaState.Look => "À voir",
            AreaState.Fix => "À corriger",
            AreaState.Urgent => "Prioritaire",
            _ => "Non vérifié",
        };

        /// <summary>Tuiles pendant l'analyse : les domaines terminés sont signalés au fur et à mesure.</summary>
        public static IEnumerable<AreaSummary> WhileScanning(HealthReport? previous, IReadOnlyCollection<HealthArea> pending)
            => All.Select(area => new AreaSummary(area, pending.Contains(area) ? AreaState.Running : AreaState.Checked,
                previous == null ? "…" : Figure(previous, area)));

        public static IReadOnlyList<AreaSummary> Summarize(HealthReport report)
            => All.Select(area => new AreaSummary(area, State(report, area), Figure(report, area))).ToList();

        private static AreaState State(HealthReport report, HealthArea area)
        {
            if (area == HealthArea.Updates && report.Updates == UpdateReading.Pending) return AreaState.Running;
            HealthLevel[] levels = report.Findings.Where(finding => finding.Area == area).Select(finding => finding.Level).ToArray();
            if (levels.Contains(HealthLevel.Critical)) return AreaState.Urgent;
            if (levels.Contains(HealthLevel.Advice)) return AreaState.Fix;
            if (report.Unavailable.Any(check => check.Area == area)) return AreaState.Unknown;
            return levels.Contains(HealthLevel.Optional) ? AreaState.Look : AreaState.Ok;
        }

        private static string Figure(HealthReport report, HealthArea area)
        {
            int Problems() => report.Findings.Count(finding =>
                finding.Area == area && finding.Level is (HealthLevel.Critical or HealthLevel.Advice));
            string Points(string none) => Problems() is int count and > 0 ? HealthText.Plural(count, "point à corriger", "points à corriger") : none;
            string? Short(string id) => report.Findings.FirstOrDefault(finding => finding.Id == id)?.Figure;

            switch (area)
            {
                case HealthArea.Updates:
                    if (report.Updates == UpdateReading.Pending) return "Recherche en cours…";
                    if (report.Updates.Status is not { } status) return "Pas de réponse";
                    if (status.Important.Count > 0) return $"{status.Important.Count} en attente";
                    return report.Findings.Any(finding => finding.Id == "reboot") ? "Redémarrage à faire" : "À jour";
                case HealthArea.Startup:
                    string programs = HealthText.Plural(report.StartupPrograms, "programme", "programmes");
                    return report.BootTime.Length > 0 ? $"{report.BootTime}, {programs}" : programs;
                case HealthArea.Stability:
                    return Short("bsod") is { Length: > 0 } crashes ? crashes : Points("Aucun incident");
                case HealthArea.Protection:
                    return Points(report.Unavailable.Any(check => check.Area == area) ? "Contrôle incomplet" : "Active");
                case HealthArea.Junk:
                    return report.ReclaimableBytes > 0 ? HealthText.Size(report.ReclaimableBytes) + " à récupérer" : "Rien à nettoyer";
                default:
                    return Short("disk-space") is { Length: > 0 } free ? free : Points("Rien à signaler");
            }
        }
    }
}
