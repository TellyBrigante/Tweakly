using System;
using System.Collections.Generic;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record HealthGroup(
        string Title, string Hint, IReadOnlyList<HealthFinding> Findings, IReadOnlyList<UndoEntry> Undo)
    {
        public int Count => Findings.Count + Undo.Count;

        /// <summary>Aperçu affiché quand le groupe est replié.</summary>
        public string Preview => string.Join(", ",
            Findings.Select(finding => finding.Fix?.Target ?? finding.Title).Concat(Undo.Select(entry => entry.Label)).Take(4)) + (Count > 4 ? "…" : "");
    }

    /// <summary>Range les constats selon qui doit agir : Tweakly, l'utilisateur, ou personne.</summary>
    internal static class HealthGroups
    {
        public const string Automatic = "Tweakly peut corriger";
        public const string Manual = "À faire toi-même";

        public static IEnumerable<HealthGroup> Build(HealthReport report, IReadOnlyList<UndoEntry> undo)
        {
            static HealthGroup Group(string title, string hint, IEnumerable<HealthFinding> findings)
                => new(title, hint, findings.ToArray(), Array.Empty<UndoEntry>());
            IEnumerable<HealthFinding> At(HealthLevel level) => report.Findings.Where(finding => finding.Level == level);

            HealthFinding[] toFix = At(HealthLevel.Critical).Concat(At(HealthLevel.Advice)).ToArray();
            HealthGroup automatic = Group(Automatic, "Coche ce que tu veux, puis clique sur « Corriger ».", toFix.Where(finding => finding.Fix != null));
            HealthGroup manual = Group(Manual, "Tweakly ne peut pas le faire à ta place : suis les étapes.", toFix.Where(finding => finding.Fix == null));
            bool urgent = manual.Findings.Any(finding => finding.Level == HealthLevel.Critical);

            return new[]
            {
                urgent ? manual : automatic,
                urgent ? automatic : manual,
                Group("Selon ton usage", "Utile ou non, c'est toi qui sais. Rien n'est coché d'avance.", At(HealthLevel.Optional)),
                Group("Pour information", "Rien d'anormal, à connaître simplement.", At(HealthLevel.Info)),
                new HealthGroup("Désactivés par Tweakly", "Un clic suffit pour revenir en arrière.", Array.Empty<HealthFinding>(), undo),
            }.Where(group => group.Count > 0);
        }
    }
}
