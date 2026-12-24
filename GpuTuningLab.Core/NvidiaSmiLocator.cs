namespace GpuTuningLab.Core;

/// <summary>
/// Emplacement complet de nvidia-smi. Le lancer par son seul nom ferait chercher Windows d'abord
/// dans le dossier de l'application, qui peut être modifiable sans droits administrateur.
/// </summary>
public static class NvidiaSmiLocator
{
    private static readonly string SystemPath =
        System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");

    private static readonly string LegacyPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");

    public static bool IsInstalled => File.Exists(SystemPath) || File.Exists(LegacyPath);

    /// <summary>Chemin existant, sinon l'emplacement standard (le lancement échouera alors proprement).</summary>
    public static string Path => !File.Exists(SystemPath) && File.Exists(LegacyPath) ? LegacyPath : SystemPath;
}
