using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Optimisation_Tool.Helpers
{
    /// <summary>
    /// Applique un profil .nip puis relit le pilote : NVIDIA Inspector ne signale pas ses échecs,
    /// seule la relecture prouve que le profil est en place.
    /// </summary>
    internal static class NvidiaProfileImport
    {
        private const int TimeoutMs = 30_000;
        /// <summary>Réglages globaux juste après le dernier import de la session : inutile de les sauvegarder, le profil suffit.</summary>
        private static Dictionary<uint, uint> _afterLastImport = new();

        public static (bool Success, string Message) Apply(string profilePath)
        {
            try
            {
                IReadOnlyList<NipProfile> profiles = NipProfile.Load(profilePath);
                bool global = profiles.Any(profile => profile.IsGlobal);
                string backup = global ? BackUpGlobal(PathLayout.NipFolder, DateTime.Now) : "";
                Import(profilePath);
                if (global) _afterLastImport = NvidiaDriverSettings.ReadCustomGlobal();

                (bool success, string message) = Describe(
                    profiles.Select(profile => (profile, (IReadOnlyDictionary<uint, uint>)NvidiaDriverSettings.ReadProfile(profile))).ToList());
                return (success, message + (backup.Length > 0 ? $" Tes réglages d'avant sont gardés dans « {backup} »." : ""));
            }
            catch (Exception ex)
            {
                AppLog.Error($"Nvidia : application de {Path.GetFileName(profilePath)}", ex);
                return (false, "Profil non appliqué : " + ex.Message);
            }
        }

        private static void Import(string profilePath)
        {
            using IDisposable lease = BundledFileTrust.OpenVerifiedLease(PathLayout.NvidiaInspector);
            var start = new ProcessStartInfo(PathLayout.NvidiaInspector) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(profilePath);
            start.ArgumentList.Add("-silentImport");
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("NVIDIA Inspector n'a pas démarré");
            if (!process.WaitForExit(TimeoutMs))
                throw new TimeoutException("NVIDIA Inspector n'a pas terminé, ferme sa fenêtre puis réessaie");
        }

        internal static (bool Success, string Message) Describe(
            IReadOnlyList<(NipProfile Profile, IReadOnlyDictionary<uint, uint> Current)> read)
        {
            int confirmed = 0, different = 0, absent = 0;
            foreach ((NipProfile profile, IReadOnlyDictionary<uint, uint> current) in read)
                foreach ((uint id, uint wanted) in profile.Settings)
                    if (!current.TryGetValue(id, out uint value)) absent++;
                    else if (value == wanted) confirmed++;
                    else different++;

            if (confirmed == 0) return (false, "Profil non appliqué : aucun réglage retrouvé dans le pilote.");
            if (different > 0) return (false, $"Profil appliqué en partie : {confirmed} réglages en place, {different} avec une autre valeur.");
            // Absent n'est pas un échec : le pilote ne garde pas un réglage qu'il ne gère plus ou qui vaut sa valeur d'origine.
            return (true, $"Profil appliqué : {confirmed} réglages vérifiés dans le pilote"
                + (absent > 0 ? $", {absent} non gérés par ce pilote ou laissés d'origine." : "."));
        }

        /// <summary>
        /// Un import global remplace tous les réglages globaux : ceux d'avant sont gardés dans la liste des profils,
        /// sauf si un profil présent les contient déjà.
        /// </summary>
        private static string BackUpGlobal(string folder, DateTime now)
        {
            Dictionary<uint, uint> current = NvidiaDriverSettings.ReadCustomGlobal();
            if (current.Count == 0 || AreSame(current, _afterLastImport)
                || Directory.EnumerateFiles(folder, "*.nip").Any(file => IsSame(file, current))) return "";
            string name = $"Mes réglages du {now:yyyy-MM-dd HH'h'mm'm'ss}.nip";
            File.WriteAllText(Path.Combine(folder, name), NvidiaDriverSettings.BuildGlobalNip(current), Encoding.Unicode);
            return name;
        }

        private static bool AreSame(IReadOnlyDictionary<uint, uint> first, IReadOnlyDictionary<uint, uint> second)
            => first.Count == second.Count && first.All(item => second.TryGetValue(item.Key, out uint value) && value == item.Value);

        internal static bool IsSame(string file, IReadOnlyDictionary<uint, uint> current)
        {
            try
            {
                return NipProfile.Load(file) is [{ IsGlobal: true } profile] && AreSame(profile.Settings, current);
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("nip:" + file, $"Nvidia : profil illisible ({Path.GetFileName(file)})", ex);
                return false;
            }
        }
    }
}
