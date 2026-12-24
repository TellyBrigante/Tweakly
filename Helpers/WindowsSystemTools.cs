using System;
using System.IO;

namespace Optimisation_Tool.Helpers
{
    internal static class WindowsSystemTools
    {
        /// <summary>Windows PowerShell 5.1, livré avec Windows mais hors de la racine de System32.</summary>
        public static string PowerShellPath => System.IO.Path.Combine(
            Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        /// <summary>L'Explorateur est dans le dossier de Windows, pas dans System32.</summary>
        public static string ExplorerPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        public static string PathFor(string executableName)
        {
            string name = System.IO.Path.GetFileName(executableName ?? "");
            if (string.IsNullOrWhiteSpace(name) || !string.Equals(name, executableName, StringComparison.Ordinal))
                throw new ArgumentException("Le nom de l'outil Windows n'est pas valide.", nameof(executableName));
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name += ".exe";

            string path = System.IO.Path.Combine(Environment.SystemDirectory, name);
            if (!File.Exists(path))
                throw new FileNotFoundException("Outil système Windows introuvable.", path);
            return path;
        }
    }
}
