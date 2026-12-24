using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Vue d'ensemble de l'arrière-plan et des dossiers inhabituels à la racine du disque.</summary>
    internal static class BackgroundChecks
    {
        // Créés par Windows, ses mises à jour, les pilotes ou les plateformes de jeu courantes. « inetpub » vide
        // est posé par une mise à jour de sécurité de Windows : il ne doit pas être supprimé.
        private static readonly HashSet<string> UsualFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            "$Recycle.Bin", "$SysReset", "$Windows.~BT", "$Windows.~WS", "$WinREAgent", "$GetCurrent", "$Extend",
            "Documents and Settings", "ESD", "inetpub", "MSOCache", "OneDriveTemp", "PerfLogs", "Program Files",
            "Program Files (x86)", "ProgramData", "Recovery", "System Volume Information", "Users", "Windows",
            "Windows.old", "Config.Msi", "Crash", "AMD", "Intel", "NVIDIA", "Drivers", "Dell", "HP", "swsetup",
            "ASUS", "MSI", "Gigabyte", "XboxGames", "SteamLibrary", "Riot Games", "Games", "Jeux", "Temp",
        };

        public static IEnumerable<HealthFinding> Background(IReadOnlyList<RunningProgram> running)
        {
            List<RunningProgram> hidden = running.Where(program => !program.HasWindow).ToList();
            if (hidden.Count == 0) yield break;
            string heaviest = string.Join(", ", hidden.Take(4).Select(program =>
                $"{program.Name.Split('_')[0]} ({HealthText.Size(program.MemoryBytes)})"));
            yield return new HealthFinding("background", HealthLevel.Info,
                $"{HealthText.Plural(hidden.Count, "programme ouvert", "programmes ouverts")} sans fenêtre",
                $"Les plus lourds : {heaviest}.")
            {
                Measure = HealthText.Size(hidden.Sum(program => program.MemoryBytes)),
                HowTo = "Dans le Gestionnaire des tâches, trie par mémoire et ferme ce que tu n'utilises pas. Laisse ce que tu ne connais pas.",
                OpenTarget = "taskmgr.exe",
                OpenLabel = "Gestionnaire",
            };
        }

        public static IEnumerable<HealthFinding> RootFolders()
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory)!;
            var unusual = new List<string>();
            foreach (DirectoryInfo folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (UsualFolders.Contains(folder.Name) || (folder.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((folder.Attributes & FileAttributes.Hidden) != 0 && ContainsProgram(folder))
                {
                    yield return new HealthFinding("root:" + folder.Name, HealthLevel.Critical,
                        $"Dossier caché avec un programme : {folder.FullName}",
                        $"Créé le {folder.CreationTime:dd/MM/yyyy}. Peu de logiciels légitimes font ça : vérifie-le et lance une analyse antivirus.")
                    { HowTo = "Ouvre le dossier et regarde si tu reconnais le programme.\nSinon, ne le lance pas et fais une analyse complète avec ton antivirus.", OpenTarget = folder.FullName };
                    continue;
                }
                unusual.Add(folder.Name);
            }
            if (unusual.Count > 0)
                yield return new HealthFinding("root-folders", HealthLevel.Info,
                    $"{HealthText.Plural(unusual.Count, "dossier non standard", "dossiers non standard")} sur {root.TrimEnd('\\')}",
                    string.Join(", ", unusual.Take(8)) + (unusual.Count > 8 ? "…" : "")
                    + ". Rien d'anormal détecté : à toi de voir si tu les reconnais.")
                { HowTo = "Rien à faire si tu les reconnais. Sinon, ouvre-les pour voir à quel logiciel ils appartiennent avant de supprimer.", OpenTarget = root };
        }

        private static bool ContainsProgram(DirectoryInfo folder)
        {
            try
            {
                return folder.EnumerateFiles("*", new EnumerationOptions
                { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true, AttributesToSkip = 0 })
                    .Any(file => file.Extension.ToLowerInvariant() is ".exe" or ".scr" or ".bat" or ".vbs" or ".ps1");
            }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
