using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Extrait le programme visé par une ligne de commande du registre ou d'une tâche.</summary>
    internal static class CommandTarget
    {
        private static readonly Regex Unquoted = new(
            @"^(.+?\.(?:exe|bat|cmd|com|scr|vbs|js|lnk|dll))(?=[\s,]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string ExecutablePath(string? command)
        {
            string text = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
            if (text.Length == 0) return "";

            if (text[0] == '"')
            {
                int end = text.IndexOf('"', 1);
                return end > 1 ? text[1..end].Trim() : "";
            }

            Match match = Unquoted.Match(text);
            return match.Success ? match.Groups[1].Value : text.Split(' ')[0];
        }

        /// <summary>
        /// Vrai seulement si l'absence est certaine : chemin complet, sur un disque présent, et dossier lisible.
        /// </summary>
        public static bool IsProvablyMissing(string path)
        {
            try
            {
                if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || File.Exists(path)) return false;

                // Un raccourci 32 bits peut être lu comme pointant vers « Program Files » au lieu de « (x86) ».
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\";
                if (path.StartsWith(programs, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), path[programs.Length..])))
                    return false;

                var drive = new DriveInfo(path[..1]);
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return false;

                // Un accès refusé ressemble à une absence : il faut remonter à un parent réellement listable.
                string? parent = Path.GetDirectoryName(path);
                while (parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
                if (parent == null) return false;
                using var entries = Directory.EnumerateFileSystemEntries(parent).GetEnumerator();
                _ = entries.MoveNext();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
