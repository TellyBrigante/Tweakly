using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record BootCost(double CpuSeconds, double DiskMegabytes, int Boots);

    /// <summary>
    /// Coût réel des programmes au démarrage, d'après les relevés de Windows lui-même
    /// (<c>System32\WDI\LogFiles\StartupInfo</c>, ceux du Gestionnaire des tâches) : processeur et disque
    /// consommés par chaque processus pendant les 90 premières secondes de la session.
    /// </summary>
    internal sealed class BootImpact
    {
        private sealed record Sample(string Path, string Key, string ParentKey, double Cpu, double Disk);

        private static readonly Regex VersionFolder = new(@"\\app-[\d.]+(?=\\)", RegexOptions.IgnoreCase);
        private readonly List<List<Sample>> _boots;

        private BootImpact(List<List<Sample>> boots) => _boots = boots;

        public int Boots => _boots.Count;

        public static BootImpact Read()
        {
            string folder = Path.Combine(Environment.SystemDirectory, "WDI", "LogFiles", "StartupInfo");
            string user = WindowsIdentity.GetCurrent().User?.Value ?? "";
            return Parse(Directory.EnumerateFiles(folder, user + "_StartupInfo*.xml").Select(File.ReadAllText));
        }

        internal static BootImpact Parse(IEnumerable<string> documents)
        {
            var boots = new List<List<Sample>>();
            foreach (string document in documents)
            {
                try
                {
                    boots.Add(XDocument.Parse(document).Root!.Elements("Process").Select(ToSample).ToList());
                }
                catch (System.Xml.XmlException)
                {
                    // Windows est peut-être en train d'écrire ce relevé : les autres suffisent.
                }
            }
            return new BootImpact(boots);
        }

        /// <summary>
        /// Additionne le programme, les fichiers de son dossier d'installation et tout ce qu'ils ont lancé.
        /// Retourne null si Windows ne l'a vu dans aucun relevé.
        /// </summary>
        public BootCost? For(string executablePath)
        {
            if (executablePath.Length == 0) return null;
            string executable = Normalize(executablePath);
            string? folder = OwnFolder(executable);
            double cpu = 0, disk = 0;
            int seen = 0;

            foreach (List<Sample> boot in _boots)
            {
                var kept = new HashSet<Sample>(boot.Where(sample =>
                    sample.Path.Equals(executable, StringComparison.OrdinalIgnoreCase)
                    || (folder != null && sample.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))));
                if (kept.Count == 0) continue;

                ILookup<string, Sample> children = boot.ToLookup(sample => sample.ParentKey);
                var pending = new Queue<Sample>(kept);
                while (pending.TryDequeue(out Sample? parent))
                {
                    foreach (Sample child in children[parent.Key])
                        if (kept.Add(child)) pending.Enqueue(child);
                }

                seen++;
                cpu += kept.Sum(sample => sample.Cpu);
                disk += kept.Sum(sample => sample.Disk);
            }
            return seen == 0 ? null : new BootCost(cpu / seen, disk / seen, seen);
        }

        private static Sample ToSample(XElement process)
        {
            // Un PID est réutilisable : seul le couple PID + heure de lancement identifie un processus.
            string Key(string pid, string time) => pid + "@" + time;
            double Number(string name) => double.TryParse(process.Element(name)?.Value,
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
            return new Sample(
                Normalize((string?)process.Attribute("Name") ?? ""),
                Key((string?)process.Attribute("PID") ?? "", process.Element("StartTime")?.Value ?? ""),
                Key(process.Element("ParentPID")?.Value ?? "", process.Element("ParentStartTime")?.Value ?? ""),
                Number("CpuUsage") / 1_000_000,
                Number("DiskUsage") / (1024 * 1024));
        }

        private static string Normalize(string path) => VersionFolder.Replace(path.Trim(), "");

        /// <summary>Dossier propre au programme, ou null s'il est partagé avec d'autres logiciels.</summary>
        private static string? OwnFolder(string executable)
        {
            string? folder = Path.GetDirectoryName(executable);
            if (string.IsNullOrEmpty(folder)) return null;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (folder.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return null;

            var shared = new[]
            {
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
                Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory,
            }.Select(Environment.GetFolderPath);
            bool isShared = Path.GetPathRoot(folder) == folder
                || shared.Any(path => folder.Equals(path, StringComparison.OrdinalIgnoreCase))
                || folder.EndsWith("\\Downloads", StringComparison.OrdinalIgnoreCase);
            return isShared ? null : folder + "\\";
        }
    }
}
