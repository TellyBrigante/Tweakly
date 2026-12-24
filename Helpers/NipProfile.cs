using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Optimisation_Tool.Helpers
{
    /// <summary>Contenu d'un profil NVIDIA Inspector (.nip) : à qui il s'applique et ses réglages numériques.</summary>
    internal sealed record NipProfile(string Name, IReadOnlyList<string> Executables, IReadOnlyDictionary<uint, uint> Settings)
    {
        /// <summary>Nom du profil global de NVIDIA, valable pour tous les jeux sans réglage dédié.</summary>
        public const string GlobalName = "Base Profile";

        public bool IsGlobal => Name.Equals(GlobalName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Lu comme du texte : beaucoup de .nip se déclarent en UTF-16 mais sont enregistrés en UTF-8,
        /// ce que la lecture directe refuse. NVIDIA Inspector procède de la même façon.
        /// </summary>
        public static XDocument Open(string path) => XDocument.Parse(File.ReadAllText(path));

        /// <summary>Lève une exception si le fichier n'est pas un profil lisible.</summary>
        public static IReadOnlyList<NipProfile> Load(string path)
        {
            static string Text(XElement parent, string name)
                => parent.Elements().FirstOrDefault(item => item.Name.LocalName == name)?.Value.Trim() ?? "";

            var profiles = new List<NipProfile>();
            foreach (XElement profile in Open(path).Descendants().Where(item => item.Name.LocalName == "Profile"))
            {
                var settings = new Dictionary<uint, uint>();
                foreach (XElement setting in profile.Descendants().Where(item => item.Name.LocalName == "ProfileSetting"))
                    if (uint.TryParse(Text(setting, "SettingID"), out uint id) && uint.TryParse(Text(setting, "SettingValue"), out uint value))
                        settings[id] = value;
                string[] executables = profile.Descendants().Where(item => item.Name.LocalName == "string")
                    .Select(item => item.Value.Trim()).Where(name => name.Length > 0).ToArray();
                profiles.Add(new NipProfile(Text(profile, "ProfileName"), executables, settings));
            }
            if (profiles.Count == 0 || profiles.All(profile => profile.Settings.Count == 0))
                throw new InvalidDataException("aucun réglage lisible dans ce fichier");
            return profiles;
        }
    }
}
