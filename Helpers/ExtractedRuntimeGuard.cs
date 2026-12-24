using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Optimisation_Tool.Helpers
{
    /// <summary>
    /// Une application .NET publiée en un seul fichier dépose ses DLL natives dans
    /// <c>%TEMP%\.net\&lt;application&gt;</c> et peut en charger une tardivement, jusqu'à sa fermeture.
    /// Si un nettoyeur les efface entre-temps, l'application plante en se fermant
    /// (<see cref="DllNotFoundException"/> dans <c>__std_type_info_destroy_list</c>).
    /// </summary>
    internal static class ExtractedRuntimeGuard
    {
        public const string FolderName = ".net";

        private static readonly List<FileStream> Held = new();

        /// <summary>Le chemin appartient-il au dossier d'extraction .NET situé sous <paramref name="root"/> ?</summary>
        public static bool IsProtected(string root, string path)
        {
            string relative = Path.GetRelativePath(root, path);
            return relative.Equals(FolderName, StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith(FolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Garde ouverts les fichiers extraits de Tweakly : aucun outil ne peut alors les effacer
        /// pendant l'exécution. Ne lève jamais d'exception, car un échec ne doit pas gêner le démarrage.
        /// </summary>
        public static int HoldOwnFiles()
        {
            try
            {
                string extractionRoot = Path.Combine(Path.GetTempPath(), FolderName);
                string directories = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "";
                foreach (string directory in directories
                             .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                             .Select(Path.TrimEndingDirectorySeparator)
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(directory) || !IsProtected(Path.GetTempPath(), directory)
                        || !directory.StartsWith(extractionRoot, StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (string file in Directory.EnumerateFiles(directory, "*.dll"))
                    {
                        try { Held.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)); }
                        catch (Exception ex) { AppLog.ErrorOnce("runtime-guard-file", "Protection des DLL extraites", ex); }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("runtime-guard", "Protection des DLL extraites", ex);
            }
            return Held.Count;
        }
    }
}
