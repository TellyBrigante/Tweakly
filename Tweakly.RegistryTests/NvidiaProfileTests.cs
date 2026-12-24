using System.IO;
using System.Text;
using Optimisation_Tool.Helpers;

/// <summary>
/// Profils NVIDIA livrés avec Tweakly. Aucun profil n'est appliqué. « --nvidia-profiles-driver » compare en plus
/// chaque profil au pilote du PC, en lecture seule.
/// </summary>
internal static class NvidiaProfileTests
{
    private static readonly string[] Shipped =
        { "Counter_Strike_2.nip", "Global.nip", "Global_Profil_K.nip", "Global_Profil_L.nip", "Global_Profil_M.nip", "Rocket League.nip" };
    private const uint DlssPreset = 283385331;

    internal static int Run()
    {
        int passed = 0, failed = 0;
        void Check(string name, bool condition)
        {
            if (condition) passed++; else { failed++; Console.Error.WriteLine("ÉCHEC " + name); }
        }

        string folder = PathLayout.NipFolder;
        foreach (string file in Shipped)
        {
            string path = Path.Combine(folder, file);
            Check("profil livré : " + file, File.Exists(path) && NipProfile.Load(path).All(profile => profile.Settings.Count > 0));
        }
        NipProfile Load(string file) => NipProfile.Load(Path.Combine(folder, file)).Single();
        Check("profils globaux reconnus", Shipped.Where(file => file.StartsWith("Global")).All(file => Load(file).IsGlobal));
        Check("profils de jeu reconnus", !Load("Rocket League.nip").IsGlobal && Load("Counter_Strike_2.nip").Executables.Contains("cs2.exe"));
        Check("préréglages DLSS K, L, M", Load("Global_Profil_K.nip").Settings[DlssPreset] == 11
            && Load("Global_Profil_L.nip").Settings[DlssPreset] == 12 && Load("Global_Profil_M.nip").Settings[DlssPreset] == 13);

        NipProfile sample = new("Jeu", Array.Empty<string>(), new Dictionary<uint, uint> { [1] = 10, [2] = 20 });
        (bool Success, string Message) Read(params (uint Id, uint Value)[] current) => NvidiaProfileImport.Describe(
            new[] { (sample, (IReadOnlyDictionary<uint, uint>)current.ToDictionary(item => item.Id, item => item.Value)) });
        Check("tout retrouvé : appliqué", Read((1, 10), (2, 20), (3, 30)).Success);
        Check("autre valeur : jamais annoncé comme réussi", Read((1, 10), (2, 99)) is { Success: false } partial && partial.Message.Contains("en partie"));
        Check("réglage absent du pilote : signalé, pas un échec", Read((1, 10)) is { Success: true } known && known.Message.Contains("1 non gérés"));
        Check("rien retrouvé : échec", Read() is { Success: false } none && none.Message.StartsWith("Profil non appliqué"));

        string temporary = Path.Combine(Path.GetTempPath(), "tweakly-nip-" + Guid.NewGuid().ToString("N") + ".nip");
        try
        {
            Dictionary<uint, uint> current = Load("Global_Profil_K.nip").Settings.ToDictionary(item => item.Key, item => item.Value);
            File.WriteAllText(temporary, NvidiaDriverSettings.BuildGlobalNip(current), Encoding.Unicode);
            Check("sauvegarde relue à l'identique", NvidiaProfileImport.IsSame(temporary, current));
            current[DlssPreset] = 12;
            Check("sauvegarde différente reconnue", !NvidiaProfileImport.IsSame(temporary, current));
            File.WriteAllText(temporary, "<tronqué");
            Check("fichier abîmé : pas une sauvegarde", !NvidiaProfileImport.IsSame(temporary, current));
        }
        finally { File.Delete(temporary); }

        Console.WriteLine($"NVIDIA profile tests: {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    internal static int CompareWithDriver()
    {
        Dictionary<uint, uint> custom = NvidiaDriverSettings.ReadCustomGlobal();
        Console.WriteLine($"Global : {NvidiaDriverSettings.ReadCurrentValues().Count} valeurs, dont {custom.Count} personnelles");
        foreach (string path in Directory.EnumerateFiles(PathLayout.NipFolder, "*.nip"))
            foreach (NipProfile profile in NipProfile.Load(path))
            {
                Dictionary<uint, uint> current = NvidiaDriverSettings.ReadProfile(profile);
                string[] other = profile.Settings.Where(item => !current.TryGetValue(item.Key, out uint value) || value != item.Value)
                    .Select(item => $"{item.Key}={item.Value}/{(current.TryGetValue(item.Key, out uint value) ? value : "absent")}").ToArray();
                Console.WriteLine(NvidiaProfileImport.Describe(new[] { (profile, (IReadOnlyDictionary<uint, uint>)current) }));
                Console.WriteLine($"{Path.GetFileName(path)} : {profile.Settings.Count - other.Length} sur {profile.Settings.Count}"
                    + $", deja en place {NvidiaProfileImport.IsSame(path, custom)} | {string.Join(" ", other.Take(12))}");
            }
        return 0;
    }
}
