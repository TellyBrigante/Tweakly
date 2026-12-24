using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Fichiers que Windows et les logiciels laissent derrière eux. Ne sont volontairement pas proposés :
    /// les caches de shaders, le Prefetch et Windows\Installer, dont la suppression ralentit le PC ou
    /// empêche de désinstaller des logiciels.
    /// </summary>
    internal static class JunkChecks
    {
        private const long MinimumShown = 50L << 20;
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string Common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        private static readonly string SystemDrive = Path.GetPathRoot(Windows)!;

        public static IEnumerable<HealthFinding> Temporary() => Folder("junk-temp",
            "Fichiers temporaires", "Laissés par des logiciels depuis plus de deux jours.",
            "Suppression définitive. Les fichiers encore utilisés restent en place.",
            TimeSpan.FromDays(2), Path.GetTempPath(), Path.Combine(Windows, "Temp"));

        public static IEnumerable<HealthFinding> ErrorReports() => Folder("junk-reports",
            "Anciens rapports d'erreur", "Rapports de plantage de plus d'une semaine, que Windows relit et réenregistre sans arrêt.",
            "Suppression définitive. L'historique des pannes reste dans les journaux de Windows.",
            TimeSpan.FromDays(7),
            Path.Combine(Common, @"Microsoft\Windows\WER\ReportArchive"),
            Path.Combine(Common, @"Microsoft\Windows\WER\ReportQueue"),
            Path.Combine(Common, @"Microsoft\Windows\WER\Temp"),
            Path.Combine(Local, @"Microsoft\Windows\WER"),
            Path.Combine(Local, "CrashDumps"));

        public static IEnumerable<HealthFinding> UpdateLeftovers()
        {
            // Une installation en attente de redémarrage a encore besoin de ces fichiers.
            if (WindowsChecks.IsRebootPending()) return Array.Empty<HealthFinding>();
            return Folder("junk-updates",
                "Restes de Windows Update", "Paquets déjà installés, téléchargés il y a plus de dix jours.",
                "Suppression définitive. Les mises à jour installées ne sont pas touchées.",
                TimeSpan.FromDays(10),
                Path.Combine(Windows, @"SoftwareDistribution\Download"),
                Path.Combine(Windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"));
        }

        /// <summary>
        /// Images mémoire complètes, souvent énormes. Les versions réduites (Windows\Minidump) sont toujours
        /// conservées. Après un écran bleu récent, la suppression n'est pas recommandée : elles aident à
        /// trouver le pilote en cause.
        /// </summary>
        public static IEnumerable<HealthFinding> MemoryDumps(int recentBlueScreens)
        {
            string[] roots = { Path.Combine(Windows, "MEMORY.DMP"), Path.Combine(Windows, "LiveKernelReports") };
            JunkSize size = JunkFiles.Measure(roots, TimeSpan.Zero, "*.dmp");
            if (size.Bytes < MinimumShown) yield break;

            bool useful = recentBlueScreens > 0;
            const string title = "Images mémoire de plantages";
            yield return new HealthFinding("junk-dumps", useful ? HealthLevel.Optional : HealthLevel.Advice, title,
                useful
                    ? "Elles aident à trouver le pilote responsable de tes écrans bleus récents : supprime-les une fois la panne réglée."
                    : "Aucun écran bleu depuis 30 jours : elles ne servent plus. Les rapports réduits sont conservés.")
            {
                HowTo = "Suppression définitive." + (useful ? " Décoché par prudence tant que la panne n'est pas trouvée." : ""),
                Measure = HealthText.Size(size.Bytes),
                ReclaimableBytes = size.Bytes,
                Fix = new HealthFix(title, Recommended: !useful, FixKind.Delete,
                    () => JunkFiles.Delete(title, roots, TimeSpan.Zero, "*.dmp")),
            };
        }

        public static IEnumerable<HealthFinding> RecycleBin()
        {
            var info = new ShellRecycleBinInfo { Size = Marshal.SizeOf<ShellRecycleBinInfo>() };
            Marshal.ThrowExceptionForHR(SHQueryRecycleBin(null, ref info));
            if (info.Bytes < MinimumShown) yield break;

            yield return new HealthFinding("junk-recycle", HealthLevel.Optional, "Corbeille",
                $"{HealthText.Plural((int)Math.Min(info.Items, int.MaxValue), "élément", "éléments")}. Vérifie qu'il n'y a rien à récupérer avant de la vider.")
            {
                HowTo = "Vider la corbeille, sans retour possible.",
                Measure = HealthText.Size(info.Bytes),
                ReclaimableBytes = info.Bytes,
                OpenTarget = "shell:RecycleBinFolder",
                Fix = new HealthFix("Corbeille", Recommended: false, FixKind.Delete, () => EmptyRecycleBin(info.Bytes)),
            };
        }

        /// <summary>
        /// Ancienne installation de Windows. Elle permet de revenir en arrière et ses droits sont particuliers :
        /// c'est à l'outil de Windows de la retirer.
        /// </summary>
        public static IEnumerable<HealthFinding> OldInstallation()
        {
            string[] names = { "Windows.old", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "$SysReset" };
            JunkSize size = JunkFiles.Measure(names.Select(name => Path.Combine(SystemDrive, name)), TimeSpan.Zero);
            if (size.Bytes < 500L << 20) yield break;

            yield return new HealthFinding("junk-old-windows", HealthLevel.Optional, "Ancienne installation de Windows",
                "Permet de revenir à la version précédente.")
            {
                HowTo = "Si ton PC fonctionne bien, ouvre Stockage Windows › Fichiers temporaires, coche l'ancienne installation, puis supprime.",
                Measure = HealthText.Size(size.Bytes),
                ReclaimableBytes = size.Bytes,
                OpenTarget = "ms-settings:storagesense",
                OpenLabel = "Stockage Windows",
            };
        }

        private static IEnumerable<HealthFinding> Folder(
            string id, string title, string detail, string effect, TimeSpan age, params string[] roots)
        {
            JunkSize size = JunkFiles.Measure(roots, age);
            if (size.Bytes < MinimumShown) yield break;
            yield return new HealthFinding(id, HealthLevel.Advice, title, detail)
            {
                HowTo = effect,
                Measure = HealthText.Size(size.Bytes),
                ReclaimableBytes = size.Bytes,
                Fix = new HealthFix(title, Recommended: true, FixKind.Delete,
                    () => JunkFiles.Delete(title, roots, age)),
            };
        }

        // ── Corbeille ────────────────────────────────────────────────────────

        private static HealthFixResult EmptyRecycleBin(long before)
        {
            const int silent = 0x1 | 0x2 | 0x4;   // sans confirmation, sans progression, sans son
            int result = SHEmptyRecycleBin(IntPtr.Zero, null, silent);
            var after = new ShellRecycleBinInfo { Size = Marshal.SizeOf<ShellRecycleBinInfo>() };
            Marshal.ThrowExceptionForHR(SHQueryRecycleBin(null, ref after));
            long freed = Math.Max(0, before - after.Bytes);
            return after.Items == 0
                ? new HealthFixResult(true, $"Corbeille vidée : {HealthText.Size(freed)} libérés", freed)
                : new HealthFixResult(false, $"Corbeille : {after.Items} élément(s) restant(s) (code 0x{result:X8})", freed);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShellRecycleBinInfo
        {
            public int Size;
            public long Bytes;
            public long Items;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string? root, ref ShellRecycleBinInfo info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr window, string? root, int flags);
    }
}
