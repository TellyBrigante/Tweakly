using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>État général de Windows : intégrité, stabilité, protection, espace disque, redémarrage.</summary>
    internal static class WindowsChecks
    {
        public static bool IsRebootPending()
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            const string current = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";
            foreach (string path in new[] { @"Component Based Servicing\RebootPending", @"WindowsUpdate\Auto Update\RebootRequired" })
            {
                using RegistryKey? key = root.OpenSubKey(current + path);
                if (key != null) return true;
            }
            return false;
        }

        public static IEnumerable<HealthFinding> Restart()
        {
            if (IsRebootPending())
            {
                yield return new HealthFinding("reboot", HealthLevel.Advice, "Redémarrage en attente",
                    "Une mise à jour de Windows attend un redémarrage pour finir de s'installer.")
                {
                    HowTo = "Enregistre ton travail, puis choisis Démarrer › Marche/Arrêt › Redémarrer. Un simple arrêt ne suffit pas toujours.",
                    OpenTarget = "ms-settings:windowsupdate", OpenLabel = "Windows Update",
                };
                yield break;
            }
            int days = (int)TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays;
            if (days >= 10)
                yield return new HealthFinding("uptime", HealthLevel.Info, $"Windows tourne depuis {days} jours",
                    "La mémoire et les services ne repartent de zéro qu'au redémarrage.")
                { HowTo = "Choisis Démarrer › Marche/Arrêt › Redémarrer. Un simple arrêt ne suffit pas toujours." };
        }

        public static IEnumerable<HealthFinding> SystemFiles()
        {
            ComponentStoreState state = ComponentStoreHealth.Read();
            yield return state == ComponentStoreState.Healthy
                ? new HealthFinding("system-files", HealthLevel.Ok, "Fichiers système", "")
                : new HealthFinding("system-files", HealthLevel.Critical, "Fichiers système endommagés",
                    state == ComponentStoreState.Repairable
                        ? "Windows signale une corruption réparable dans ses propres fichiers."
                        : "Windows signale une corruption qu'il ne peut pas réparer seul.")
                {
                    HowTo = "Sauvegarde tes fichiers importants par précaution.\n"
                        + "Ouvre Récupération, puis « Résoudre les problèmes à l'aide de Windows Update » : Windows se réinstalle sur place et garde tes fichiers et tes logiciels.",
                    OpenTarget = "ms-settings:recovery", OpenLabel = "Récupération",
                };
        }

        public static IEnumerable<HealthFinding> PowerLosses()
        {
            List<DateTime> losses = EventQueries.PowerLosses();
            if (losses.Count < 2) yield break;
            yield return new HealthFinding("power-loss", HealthLevel.Advice, $"{losses.Count} arrêts brutaux en 30 jours",
                string.Join(", ", losses.Take(5).Select(when => when.ToString("dd/MM")))
                + ". Sans écran bleu : coupure de courant, alimentation, surchauffe ou blocage complet.")
            {
                HowTo = "Vérifie la prise, la multiprise et le câble d'alimentation.\n"
                    + "Surveille les températures en jeu dans la page Monitoring.\n"
                    + "Si ça recommence, fais tester l'alimentation du PC.",
                OpenTarget = "page:EventLog", OpenLabel = "Voir le détail",
            };
        }

        public static IEnumerable<HealthFinding> Antivirus()
        {
            var products = new List<(string Name, bool Active, bool UpToDate)>();
            using (var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementBaseObject product in results)
                {
                    using (product)
                    {
                        (bool active, bool upToDate) = DecodeProductState(Convert.ToInt32(product["productState"]));
                        products.Add((Convert.ToString(product["displayName"]) ?? "Antivirus", active, upToDate));
                    }
                }
            }

            var running = products.Where(product => product.Active).ToList();
            if (running.Count == 0)
                yield return new HealthFinding("antivirus", HealthLevel.Critical, "Aucun antivirus actif",
                    "La protection en temps réel est désactivée.")
                { HowTo = "Ouvre Sécurité Windows › Protection contre les virus et menaces, puis active la protection en temps réel.",
                  OpenTarget = "windowsdefender://threat", OpenLabel = "Sécurité Windows" };
            else if (running.All(product => !product.UpToDate))
                yield return new HealthFinding("antivirus", HealthLevel.Advice, "Antivirus pas à jour",
                    $"{running[0].Name} utilise d'anciennes signatures.")
                { HowTo = "Ouvre ton antivirus et lance la recherche de mises à jour.",
                  OpenTarget = "windowsdefender://threat", OpenLabel = "Sécurité Windows" };
            else
                yield return new HealthFinding("antivirus", HealthLevel.Ok, "Antivirus", "");
        }

        /// <summary>productState : l'octet du milieu indique l'activité, le dernier l'âge des signatures.</summary>
        internal static (bool Active, bool UpToDate) DecodeProductState(int state)
            => (((state >> 12) & 0xF) == 1, (state & 0xF0) == 0);

        public static IEnumerable<HealthFinding> Firewall()
        {
            // Un pare-feu tiers désactive normalement celui de Windows.
            using (var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName FROM FirewallProduct"))
            using (ManagementObjectCollection results = searcher.Get())
                if (results.Count > 0) yield break;

            object policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;
            bool enabled = true;
            try
            {
                int active = ((dynamic)policy).CurrentProfileTypes;
                foreach (int profile in new[] { 1, 2, 4 })
                    if ((active & profile) != 0) enabled &= (bool)((dynamic)policy).FirewallEnabled[profile];
            }
            finally { Marshal.FinalReleaseComObject(policy); }

            yield return enabled
                ? new HealthFinding("firewall", HealthLevel.Ok, "Pare-feu", "")
                : new HealthFinding("firewall", HealthLevel.Critical, "Pare-feu désactivé",
                    "Le réseau actuel n'est pas filtré.")
                { HowTo = "Ouvre Sécurité Windows › Pare-feu et protection du réseau, choisis le réseau marqué « actif », puis active le pare-feu.",
                  OpenTarget = "windowsdefender://network", OpenLabel = "Sécurité Windows" };
        }

        public static IEnumerable<HealthFinding> UserAccountControl()
        {
            object? value = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", 1);
            if (value is 0)
                yield return new HealthFinding("uac", HealthLevel.Advice, "Contrôle de compte désactivé",
                    "N'importe quel programme obtient les droits administrateur sans te demander.")
                { HowTo = "Remonte le curseur sur « Par défaut », puis redémarre le PC.",
                  OpenTarget = "UserAccountControlSettings.exe", OpenLabel = "Réglage Windows" };
        }

        public static IEnumerable<HealthFinding> SystemDriveSpace()
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            double percent = 100.0 * drive.AvailableFreeSpace / drive.TotalSize;
            HealthLevel level = percent < 5 ? HealthLevel.Critical : percent < 10 ? HealthLevel.Advice : HealthLevel.Ok;
            string free = HealthText.Size(drive.AvailableFreeSpace) + " libres";
            yield return level == HealthLevel.Ok
                ? new HealthFinding("disk-space", level, "Espace disque", "") { Figure = free }
                : new HealthFinding("disk-space", level, "Disque de Windows presque plein",
                    $"Il reste {free} sur {drive.Name.TrimEnd('\\')}. En dessous de 10 %, Windows ralentit et ses mises à jour échouent.")
                {
                    Figure = free,
                    HowTo = "Supprime d'abord les fichiers inutiles proposés ici.\nDésinstalle ensuite les logiciels et les jeux que tu n'utilises plus.",
                    OpenTarget = "ms-settings:storagesense", OpenLabel = "Stockage Windows",
                };
        }
    }
}
