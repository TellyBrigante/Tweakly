using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Ce qui se lance avec Windows : programmes et services. Le conseil vient du catalogue, le chiffre des
    /// relevés de Windows. Un programme inconnu est montré sans jugement et jamais présélectionné.
    /// </summary>
    internal static class StartupChecks
    {
        private const double NoticeableSeconds = 2;

        public static IEnumerable<HealthFinding> Programs(
            IReadOnlyList<StartupEntry> entries, BootImpact? impact, IReadOnlyList<RunningProgram> running)
        {
            var findings = new List<(HealthFinding Finding, double Cost)>();
            foreach (StartupEntry entry in entries.Where(entry => entry.Enabled))
            {
                if (CommandTarget.IsProvablyMissing(entry.ExecutablePath))
                {
                    findings.Add((Missing(entry), 0));
                    continue;
                }

                BootCost? cost = impact?.For(entry.ExecutablePath);
                RunningProgram? open = FindRunning(entry.ExecutablePath, running);
                if (SuspiciousLocation(entry.ExecutablePath) is { } place)
                {
                    findings.Add((Suspicious(entry, place), double.MaxValue));
                    continue;
                }

                KnownProgram? known = KnownPrograms.Find(entry.Name, entry.Command);
                if (known?.Verdict == StartupVerdict.Keep) continue;
                findings.Add((Describe(entry, known, cost, open), cost?.CpuSeconds ?? 0));
            }
            return findings.OrderByDescending(item => item.Cost).Select(item => item.Finding).ToList();
        }

        public static IEnumerable<HealthFinding> Services(
            IReadOnlyList<ServiceEntry> services, IReadOnlyList<RunningProgram> running)
        {
            foreach (ServiceEntry service in services)
            {
                if (KnownPrograms.FindService(service.Name) is not { } known) continue;
                bool unneeded = known.Verdict == StartupVerdict.Unneeded;
                string title = known.Patterns.Length > 1
                    ? $"{known.Name} (service {service.Name})"
                    : $"{known.Name} (service)";
                yield return new HealthFinding("service:" + service.Name,
                    unneeded ? HealthLevel.Advice : HealthLevel.Optional, $"{title.Replace(" (service)", "")} tourne en permanence",
                    known.Reason + MemoryNote(FindRunning(CommandTarget.ExecutablePath(service.ImagePath), running)))
                {
                    HowTo = "Passer son service en démarrage manuel : Windows ne le lance plus tout seul. Réactivable ici à tout moment.",
                    Fix = new HealthFix(title, unneeded, FixKind.Startup, () =>
                    {
                        UndoEntry undo = ServiceEntries.SetManual(service, title);
                        return new HealthFixResult(true, $"{title} : ne se lancera plus tout seul", Undo: undo);
                    }),
                };
            }
        }

        private static HealthFinding Describe(StartupEntry entry, KnownProgram? known, BootCost? cost, RunningProgram? open)
        {
            bool unneeded = known?.Verdict == StartupVerdict.Unneeded;
            string title = known == null ? entry.Name : DisplayName(entry, known);
            string reason = known?.Reason ?? "Programme non répertorié : garde-le si tu en as besoin dès l'ouverture de Windows.";

            return new HealthFinding($"startup:{entry.Source}:{entry.Id}",
                unneeded ? HealthLevel.Advice : HealthLevel.Optional, $"{title} se lance avec Windows", reason + MemoryNote(open))
            {
                HowTo = "Ne plus le lancer tout seul. Il reste installé et s'ouvre normalement. Réactivable ici à tout moment.",
                Measure = cost is { CpuSeconds: >= NoticeableSeconds } ? $"{HealthText.Seconds(cost.CpuSeconds)} de processeur" : "",
                MeasureHint = "Relevé par Windows : temps de calcul cumulé de tous les cœurs pendant les 90 premières secondes"
                    + (cost == null ? "." : $", en moyenne sur {HealthText.Plural(cost.Boots, "démarrage", "démarrages")}."),
                Fix = DisableFix(entry, title, unneeded),
            };
        }

        private static HealthFinding Missing(StartupEntry entry) => new(
            $"startup:{entry.Source}:{entry.Id}", HealthLevel.Advice, $"{entry.Name} : programme supprimé",
            "Windows essaie encore de le lancer à chaque démarrage : " + entry.ExecutablePath)
        { HowTo = "Désactiver ce lancement, qui ne sert plus à rien.", Fix = DisableFix(entry, entry.Name, recommended: true) };

        private static HealthFinding Suspicious(StartupEntry entry, string place) => new(
            $"startup:{entry.Source}:{entry.Id}", HealthLevel.Critical, $"{entry.Name} : emplacement inhabituel",
            $"Se lance avec Windows depuis {place}, comme le font beaucoup de logiciels malveillants. {entry.ExecutablePath}")
        { HowTo = "Coche-le pour le désactiver si tu ne le connais pas, puis lance une analyse antivirus.", Fix = DisableFix(entry, entry.Name, recommended: false) };

        private static HealthFix DisableFix(StartupEntry entry, string title, bool recommended)
            => new(title, recommended, FixKind.Startup, () =>
            {
                UndoEntry undo = StartupEntries.Disable(entry) with { Label = title };
                return new HealthFixResult(true, $"{title} : ne se lancera plus avec Windows", Undo: undo);
            });

        /// <summary>Dossiers où aucun logiciel légitime ne s'installe durablement.</summary>
        internal static string? SuspiciousLocation(string executable)
        {
            string? folder = Path.GetDirectoryName(executable);
            if (string.IsNullOrEmpty(folder)) return null;
            string Special(Environment.SpecialFolder id) => Environment.GetFolderPath(id);
            bool Is(string path) => folder.Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            bool Under(string path) => (folder + "\\").StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

            string windows = Special(Environment.SpecialFolder.Windows);
            if (Under(Path.GetTempPath()) || Under(Path.Combine(windows, "Temp"))) return "un dossier temporaire";
            if (Under(Path.Combine(Path.GetPathRoot(windows)!, "Users", "Public"))) return "le dossier public";
            if (Is(Special(Environment.SpecialFolder.ApplicationData)) || Is(Special(Environment.SpecialFolder.LocalApplicationData))
                || Is(Special(Environment.SpecialFolder.CommonApplicationData))) return "la racine d'un dossier de données";
            return null;
        }

        private static RunningProgram? FindRunning(string executable, IReadOnlyList<RunningProgram> running)
            => executable.Length == 0 ? null : running.FirstOrDefault(program =>
                executable.StartsWith(program.Folder, StringComparison.OrdinalIgnoreCase));

        private static string MemoryNote(RunningProgram? open)
            => open is { HasWindow: false } ? $" En arrière-plan : {HealthText.Size(open.MemoryBytes)} de mémoire." : "";

        /// <summary>Une famille (« Messagerie ») ne dit pas de quel logiciel il s'agit : le nom d'origine est ajouté.</summary>
        private static string DisplayName(StartupEntry entry, KnownProgram known)
            => known.Patterns.Length > 2 && !entry.Name.Contains(known.Name, StringComparison.OrdinalIgnoreCase)
                ? $"{entry.Name} ({known.Name.ToLowerInvariant()})"
                : known.Name;
    }
}
