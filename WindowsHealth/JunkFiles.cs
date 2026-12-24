using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record JunkSize(long Bytes, int Files);

    /// <summary>
    /// Mesure et supprime des fichiers à l'intérieur de dossiers connus. Les jonctions ne sont jamais
    /// suivies, les fichiers utilisés sont laissés en place et l'espace annoncé est celui réellement libéré.
    /// </summary>
    internal static class JunkFiles
    {
        /// <summary><paramref name="minimumAge"/> épargne ce qu'un installateur ou un logiciel utilise encore.</summary>
        public static JunkSize Measure(IEnumerable<string> roots, TimeSpan minimumAge, string pattern = "*")
        {
            long bytes = 0;
            int files = 0;
            foreach (FileInfo file in Candidates(roots, minimumAge, pattern))
            {
                bytes += file.Length;
                files++;
            }
            return new JunkSize(bytes, files);
        }

        public static HealthFixResult Delete(string label, IEnumerable<string> roots, TimeSpan minimumAge, string pattern = "*")
        {
            string[] folders = roots.ToArray();
            long freed = 0;
            int deleted = 0, kept = 0;
            foreach (FileInfo file in Candidates(folders, minimumAge, pattern).ToList())
            {
                try
                {
                    long length = file.Length;
                    if (file.IsReadOnly) file.IsReadOnly = false;
                    file.Delete();
                    freed += length;
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    kept++;   // utilisé par un programme ouvert
                }
            }
            // Avec un motif précis, seuls ces fichiers sont visés : les dossiers appartiennent à Windows.
            if (pattern == "*")
                foreach (string root in folders) RemoveEmptyFolders(root, minimumAge);

            string message = $"{label} : {HealthText.Size(freed)} libérés"
                + (kept > 0 ? $", {HealthText.Plural(kept, "fichier utilisé laissé", "fichiers utilisés laissés")} en place" : "");
            return new HealthFixResult(deleted > 0 || kept == 0, message, freed);
        }

        private static IEnumerable<FileInfo> Candidates(IEnumerable<string> roots, TimeSpan minimumAge, string pattern)
        {
            DateTime limit = DateTime.UtcNow - minimumAge;
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(root))
                {
                    var single = new FileInfo(root);
                    if (single.LastWriteTimeUtc <= limit) yield return single;
                    continue;
                }
                if (!Directory.Exists(root)) continue;
                foreach (FileInfo file in new DirectoryInfo(root).EnumerateFiles(pattern, Options()))
                {
                    if (ExtractedRuntimeGuard.IsProtected(root, file.FullName)) continue;
                    // Un fichier extrait d'une archive garde sa vieille date : la création compte aussi.
                    if (file.LastWriteTimeUtc <= limit && file.CreationTimeUtc <= limit) yield return file;
                }
            }
        }

        private static void RemoveEmptyFolders(string root, TimeSpan minimumAge)
        {
            if (!Directory.Exists(root)) return;
            DateTime limit = DateTime.UtcNow - minimumAge;
            List<DirectoryInfo> folders = new DirectoryInfo(root).EnumerateDirectories("*", Options())
                .Where(folder => folder.CreationTimeUtc <= limit && !ExtractedRuntimeGuard.IsProtected(root, folder.FullName))
                .OrderByDescending(folder => folder.FullName.Length)
                .ToList();
            foreach (DirectoryInfo folder in folders)
            {
                try { folder.Delete(recursive: false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* non vide ou utilisé */ }
            }
        }

        private static EnumerationOptions Options() => new()
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
    }
}
