using System;
using System.Collections.Generic;
using System.Linq;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Écrans bleus et blocages graphiques, avec la marche à suivre. Le rapprochement des deux est une piste
    /// annoncée comme telle, jamais une preuve.
    /// </summary>
    internal static class StabilityChecks
    {
        private static readonly TimeSpan Related = TimeSpan.FromHours(24);

        public static IEnumerable<HealthFinding> BlueScreens(IReadOnlyList<BlueScreen> crashes, IReadOnlyList<GraphicsFault> faults)
        {
            if (crashes.Count == 0)
            {
                yield return new HealthFinding("bsod", HealthLevel.Ok, "Écrans bleus", "");
                yield break;
            }

            var codes = crashes.GroupBy(crash => crash.Code).OrderByDescending(group => group.Count()).ToList();
            string dates = string.Join(", ", crashes.Take(5).Select(crash => crash.When.ToString("dd/MM")));
            string cause = codes.Count == 1 && crashes.Count > 1
                ? $"Toujours le même code : {BugCheckNames.Describe(codes[0].Key)}"
                : string.Join(" ", codes.Take(3).Select(group => BugCheckNames.Describe(group.Key)));
            GraphicsFault? before = FaultBefore(crashes, faults, out BlueScreen? followed);
            string family = HardwareNamer.BugCheckFamily(codes[0].Key);
            string lead = before == null ? ""
                : $" À vérifier en premier : la carte graphique. Son pilote a signalé une erreur le {before.When:dd/MM à HH:mm}, {Delay(followed!.When - before.When)} avant l'écran bleu du {followed.When:dd/MM}.";

            string count = HealthText.Plural(crashes.Count, "écran bleu", "écrans bleus");
            yield return new HealthFinding("bsod", HealthLevel.Critical, $"{count} en 30 jours", $"{dates}. {cause}{lead}")
            {
                Figure = count,
                HowTo = Steps(before != null ? "gpu" : family),
                OpenTarget = "page:EventLog",
                OpenLabel = "Voir le détail",
            };
        }

        public static IEnumerable<HealthFinding> Graphics(IReadOnlyList<GraphicsFault> faults, bool stepsAlreadyGiven)
        {
            if (faults.Count == 0) yield break;
            yield return new HealthFinding("graphics", faults.Count > 1 ? HealthLevel.Advice : HealthLevel.Info,
                HealthText.Plural(faults.Count, "blocage de la carte graphique", "blocages de la carte graphique") + " en 30 jours",
                string.Join(", ", faults.Reverse().Take(5).Select(fault => fault.When.ToString("dd/MM à HH:mm")))
                + ". L'image se fige ou l'écran devient noir un instant, puis Windows relance le pilote.")
            { HowTo = stepsAlreadyGiven ? "Suis les étapes indiquées pour les écrans bleus." : Steps("gpu"), OpenTarget = "page:EventLog", OpenLabel = "Voir le détail" };
        }

        /// <summary>L'erreur graphique la plus proche avant un écran bleu, à moins d'une journée.</summary>
        internal static GraphicsFault? FaultBefore(
            IReadOnlyList<BlueScreen> crashes, IReadOnlyList<GraphicsFault> faults, out BlueScreen? followed)
        {
            var pair = (from crash in crashes
                        from fault in faults
                        let delay = crash.When - fault.When
                        where delay >= TimeSpan.Zero && delay <= Related
                        orderby delay
                        select (crash, fault)).FirstOrDefault();
            followed = pair.crash;
            return pair.fault;
        }

        internal static string Steps(string family) => family switch
        {
            "gpu" => "Remets la carte graphique à ses réglages d'origine si tu l'as overclockée ou undervoltée.\n"
                + "Réinstalle son pilote avec l'option « Installation propre », ou reviens à la version précédente si les pannes ont commencé après une mise à jour.\n"
                + "Si ça recommence, vérifie sa température en jeu et ses câbles d'alimentation.",
            "ram" or "ram-or-driver" => "Remets la mémoire à sa vitesse d'origine dans le BIOS (désactive XMP ou EXPO).\n"
                + "Lance l'outil « Diagnostic de mémoire Windows » depuis le menu Démarrer.\n"
                + "S'il trouve des erreurs, teste les barrettes une par une.",
            "disk" => "Sauvegarde tes fichiers importants.\n"
                + "Regarde la santé des disques dans la page Diagnostic.\n"
                + "Vérifie le câble ou la fixation du disque de Windows.",
            "cpu" => "Remets le BIOS à ses réglages d'origine : overclocking, tension et mémoire.\n"
                + "Installe la dernière version du BIOS depuis le site du fabricant de la carte mère.\n"
                + "Surveille la température du processeur dans la page Monitoring.",
            _ => "Mets à jour les pilotes de la carte graphique, du réseau et du chipset depuis le site du fabricant.\n"
                + "Débranche les périphériques USB ajoutés récemment et retire les derniers logiciels installés.\n"
                + "Si ça recommence, garde les images mémoire : elles permettent de trouver le pilote en cause.",
        };

        private static string Delay(TimeSpan delay) => delay.TotalHours >= 1
            ? HealthText.Plural((int)Math.Round(delay.TotalHours), "heure", "heures")
            : HealthText.Plural(Math.Max(1, (int)Math.Round(delay.TotalMinutes)), "minute", "minutes");
    }
}
