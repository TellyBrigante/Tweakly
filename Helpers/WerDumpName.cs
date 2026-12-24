using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Optimisation_Tool.Helpers
{
    /// <summary>
    /// Date réelle d'un plantage, lue dans le nom de son image mémoire. Windows réécrit les mêmes rapports dans
    /// ses journaux plusieurs fois par jour : l'heure de la ligne n'est pas celle du plantage.
    /// </summary>
    internal static class WerDumpName
    {
        private static readonly Regex Live = new(@"\b[A-Z][A-Z0-9_]*-(\d{8})-(\d{4})(\d{2})?\.dmp", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Mini = new(@"\b(\d{6})-\d+-\d+\.dmp", RegexOptions.CultureInvariant);

        /// <summary>Nom du fichier (« WATCHDOG-20261127-1519.dmp », « 122026-13906-01.dmp »), ou vide.</summary>
        public static string Find(string text)
        {
            Match match = Live.Match(text);
            if (!match.Success) match = Mini.Match(text);
            return match.Success ? match.Value : "";
        }

        /// <summary>L'heure manque dans le nom d'un écran bleu : seule la date est alors fiable.</summary>
        public static bool TryGetTime(string text, out DateTime when, out bool hasTime)
        {
            Match live = Live.Match(text);
            hasTime = live.Success;
            if (live.Success)
                return DateTime.TryParseExact(live.Groups[1].Value + live.Groups[2].Value, "yyyyMMddHHmm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
            Match mini = Mini.Match(text);
            when = default;
            return mini.Success && DateTime.TryParseExact(mini.Groups[1].Value, "MMddyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
        }
    }
}
