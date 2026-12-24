using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Optimisation_Tool.WindowsHealth
{
    internal enum StartupVerdict { Keep, Depends, Unneeded }

    internal sealed record KnownProgram(string Name, StartupVerdict Verdict, string Reason, params string[] Patterns);

    /// <summary>
    /// Programmes courants au démarrage de Windows. Le premier motif trouvé dans « nom|commande » l'emporte :
    /// les programmes à garder (sécurité, audio, refroidissement) sont donc listés en premier.
    /// Un programme absent du catalogue n'est jamais jugé : il est présenté avec sa mesure, sans conseil.
    /// </summary>
    internal static class KnownPrograms
    {
        private static readonly Regex UserFolder = new(@"[a-z]:\\Users\\[^\\]+\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const string Updater = "Installe les correctifs de sécurité, puis se referme.";
        private const string Cooling = "Pilote le refroidissement ou les réglages du matériel.";
        private const string Security = "Protège le PC.";
        private const string Audio = "Fait partie du pilote audio.";
        private const string Launcher = "Lanceur de jeux : il s'ouvre tout seul quand tu lances un jeu.";
        private const string Browser = "Navigateur : il s'ouvre aussi vite quand tu en as besoin.";
        private const string Messaging = "Utile seulement si tu veux recevoir les messages dès l'ouverture de Windows.";
        private const string Sync = "Utile seulement si tu veux synchroniser tes fichiers en permanence.";
        private const string Peripheral = "Applique les profils de tes périphériques (touches, DPI, éclairage).";
        private const string OnDemand = "N'a pas besoin de tourner en permanence : ouvre-le quand tu t'en sers.";

        private static readonly KnownProgram[] Programs =
        {
            // ── À garder ─────────────────────────────────────────────────────
            new("Tweakly", StartupVerdict.Keep, "Activé dans les réglages de Tweakly.", "tweakly"),
            new("Sécurité Windows", StartupVerdict.Keep, Security, "securityhealth"),
            new("Antivirus", StartupVerdict.Keep, Security, "malwarebytes", "mbamtray", "bitdefender", "bdagent",
                "avast", "avgui", "kaspersky", "avp.exe", "norton", "eset", "egui.exe", "sophos", "avira"),
            new("Gestionnaire de mots de passe", StartupVerdict.Keep, "Remplit tes identifiants.",
                "1password", "bitwarden", "keepass", "dashlane", "lastpass", "proton pass"),
            new("Audio Realtek", StartupVerdict.Keep, Audio, "rtkaud", "ravcpl", "rthdvcpl", "realtek"),
            new("Traitement audio", StartupVerdict.Keep, Audio, "nahimic", "maxxaudio", "wavessvc", "dolby", "sonicstudio"),
            new("Pavé tactile", StartupVerdict.Keep, "Fait partie du pilote du pavé tactile.", "syntp", "synaptics", "etdctrl", "elantech"),
            new("Refroidissement et matériel", StartupVerdict.Keep, Cooling, "fancontrol", "icue", "nzxt cam", "nzxt.cam",
                "l-connect", "argus monitor", "speedfan", "liquidctl", "aquasuite"),
            new("MSI Afterburner", StartupVerdict.Keep, "Applique ton réglage de carte graphique et sa courbe de ventilation.", "msiafterburner", "afterburner"),
            new("Mise à jour de navigateur", StartupVerdict.Keep, Updater,
                "googleupdate", "microsoftedgeupdate", "bravesoftwareupdate", "braveupdate"),

            // ── Inutiles au démarrage ────────────────────────────────────────
            new("Steam", StartupVerdict.Unneeded, Launcher, "\\steam.exe"),
            new("Epic Games", StartupVerdict.Unneeded, Launcher, "epicgameslauncher"),
            new("EA app", StartupVerdict.Unneeded, Launcher, "eadesktop", "ealauncher", "\\origin.exe"),
            new("Ubisoft Connect", StartupVerdict.Unneeded, Launcher, "ubisoftconnect", "ubisoft game launcher", "\\upc.exe"),
            new("GOG Galaxy", StartupVerdict.Unneeded, Launcher, "galaxyclient"),
            new("Battle.net", StartupVerdict.Unneeded, Launcher, "battle.net"),
            new("Riot Client", StartupVerdict.Unneeded, Launcher, "riotclient"),
            new("Rockstar Games", StartupVerdict.Unneeded, Launcher, "rockstar games"),
            new("Firefox", StartupVerdict.Unneeded, Browser, "\\firefox.exe"),
            new("Chrome", StartupVerdict.Unneeded, Browser, "\\chrome.exe", "googlechromeautolaunch"),
            new("Edge", StartupVerdict.Unneeded, Browser, "\\msedge.exe", "microsoftedgeautolaunch"),
            new("Brave", StartupVerdict.Unneeded, Browser, "\\brave.exe"),
            new("Opera", StartupVerdict.Unneeded, Browser, "\\opera\\", "opera gx", "opera browser assistant"),
            new("Vivaldi", StartupVerdict.Unneeded, Browser, "\\vivaldi.exe"),
            new("Spotify", StartupVerdict.Unneeded, OnDemand, "spotify"),
            new("Deezer", StartupVerdict.Unneeded, OnDemand, "deezer"),
            new("iTunes Helper", StartupVerdict.Unneeded, "Sert uniquement à ouvrir iTunes quand tu branches un iPhone.", "ituneshelper"),
            new("QuickTime", StartupVerdict.Unneeded, "Abandonné par Apple sur Windows.", "qttask"),
            new("Skype", StartupVerdict.Unneeded, "Service fermé par Microsoft.", "skype"),
            new("Zoom", StartupVerdict.Unneeded, "S'ouvre tout seul quand tu rejoins une réunion.", "\\zoom.exe"),
            new("Adobe Creative Cloud", StartupVerdict.Unneeded, "Les logiciels Adobe s'ouvrent sans lui.", "creative cloud", "adobegcinvoker", "aamupdater", "ccxprocess"),
            new("Adobe Acrobat", StartupVerdict.Unneeded, "Accélère à peine l'ouverture des PDF.", "acrotray", "reader_sl", "acrobat assistant", "adobecollabsync"),
            new("Java Updater", StartupVerdict.Unneeded, "Vérifie les mises à jour de Java une fois par mois.", "jusched"),
            new("Optimiseur tiers", StartupVerdict.Unneeded, "Un optimiseur qui reste ouvert consomme ce qu'il prétend libérer.",
                "ccleaner", "advanced systemcare", "driver booster", "iobit", "wise care", "glary", "auslogics"),
            new("Client torrent", StartupVerdict.Unneeded, OnDemand, "utorrent", "bittorrent", "qbittorrent"),
            new("Reallusion Hub", StartupVerdict.Unneeded, "Sert aux achats et mises à jour Reallusion. Les logiciels s'ouvrent sans lui.", "reallusion hub", "rlhub"),
            new("ASUS DriverHub", StartupVerdict.Unneeded, "Propose des pilotes ASUS : ouvre-le quand tu en cherches un.", "asusdriverhub", "driverhub"),
            new("Samsung Magician", StartupVerdict.Unneeded, OnDemand, "samsungmagician", "samsung magician"),
            new("Utilitaire d'imprimante", StartupVerdict.Unneeded, "L'impression fonctionne sans lui.",
                "hpprintscandoctor", "hp smart", "hpnetworkcommunicator", "epson event manager", "eeventmanager", "canon quick menu", "cnqmmain", "brstmon"),
            new("Docker Desktop", StartupVerdict.Unneeded, OnDemand, "docker desktop"),
            new("Envoyer à OneNote", StartupVerdict.Unneeded, OnDemand, "onenotem"),
            new("CyberLink", StartupVerdict.Unneeded, OnDemand, "cyberlink", "power2go"),
            new("Overwolf", StartupVerdict.Unneeded, "Les applis Overwolf s'ouvrent avec leur jeu.", "overwolf"),

            // ── Selon l'usage ────────────────────────────────────────────────
            new("Discord", StartupVerdict.Depends, Messaging, "discord"),
            new("Messagerie", StartupVerdict.Depends, Messaging, "whatsapp", "telegram", "\\slack", "signal", "ms-teams", "msteams", "\\teams", "messenger"),
            new("OneDrive", StartupVerdict.Depends, Sync, "onedrive"),
            new("Synchronisation de fichiers", StartupVerdict.Depends, Sync, "dropbox", "googledrivefs", "icloud", "megasync", "pcloud", "nextcloud"),
            new("Logitech G HUB", StartupVerdict.Depends, Peripheral, "lghub"),
            new("Logiciel de périphérique", StartupVerdict.Depends, Peripheral, "razer", "steelseries", "logioptions", "roccat", "hyperx", "wooting", "streamdeck", "stream deck"),
            new("Armoury Crate", StartupVerdict.Depends, Peripheral, "armoury", "aura"),
            new("ASUS Update", StartupVerdict.Depends, "Met à jour les utilitaires ASUS.", "asusupdate"),
            new("VPN", StartupVerdict.Depends, "Utile seulement si tu veux être connecté au VPN dès l'ouverture de Windows.",
                "nordvpn", "protonvpn", "expressvpn", "surfshark", "tailscale", "wireguard", "mullvad", "cyberghost"),
            new("Contrôle à distance", StartupVerdict.Depends, "Utile seulement si quelqu'un doit pouvoir se connecter à ce PC en ton absence.",
                "teamviewer", "anydesk", "rustdesk", "parsec"),
            new("Logiciel de carte graphique", StartupVerdict.Depends, "Utile pour l'overlay et l'enregistrement. Le pilote fonctionne sans.",
                "nvidia app", "nvbackend", "geforce experience", "amd software", "radeonsoftware", "\\cncmd"),
            new("Outil de personnalisation", StartupVerdict.Depends, "À garder si tu l'utilises tous les jours.",
                "powertoys", "wallpaper", "rainmeter", "sharex", "lightshot", "autohotkey", "\\flux", "everything.exe", "translucenttb"),
            new("Lien avec Windows", StartupVerdict.Depends, "Utile seulement si ton téléphone est relié au PC.", "yourphone", "phoneexperiencehost"),
            new("Base de données Reallusion", StartupVerdict.Depends, "Démarre une base de données utilisée par les logiciels Reallusion.", "startrlcms", "rlrunutility"),
        };

        // Services non Windows lancés automatiquement. Même règle : rien n'est jugé hors catalogue.
        private static readonly KnownProgram[] Services =
        {
            new("HP Print and Scan Doctor", StartupVerdict.Unneeded, "Outil de dépannage HP. L'impression fonctionne sans lui.", "hpprintscandoctorservice"),
            new("EA Background Service", StartupVerdict.Unneeded, "Se relance avec l'EA app.", "eabackgroundservice"),
            new("Overwolf Updater", StartupVerdict.Unneeded, "Se relance avec Overwolf.", "overwolfupdater"),
            new("TeamViewer", StartupVerdict.Depends, "Utile seulement si on doit pouvoir se connecter à ce PC en ton absence.", "teamviewer"),
            new("AnyDesk", StartupVerdict.Depends, "Utile seulement si on doit pouvoir se connecter à ce PC en ton absence.", "anydesk"),
            new("Appareils mobiles Apple", StartupVerdict.Depends, "Utile seulement si tu branches un iPhone ou un iPad à ce PC.", "apple mobile device service"),
            new("Bonjour", StartupVerdict.Depends, "Utile pour AirPlay, iTunes et certaines imprimantes réseau.", "bonjour service"),
            new("Samsung Magician", StartupVerdict.Depends, "Utile seulement pour le logiciel Samsung. Le SSD fonctionne sans.", "samsungmagiciansvc", "cmigrationservice"),
            new("Serveur Houdini", StartupVerdict.Depends, "Nécessaire à Houdini : à garder si tu l'utilises.", "houdiniserver", "houdinilicenseserver"),
            new("Reallusion", StartupVerdict.Depends, "Nécessaire aux logiciels Reallusion : à garder si tu les utilises.", "rlhostservice"),
        };

        public static KnownProgram? Find(string name, string command)
        {
            // Le nom du compte Windows ne doit jamais servir à reconnaître un programme.
            string text = name + "|" + UserFolder.Replace(command, @"\");
            return Programs.FirstOrDefault(program => Matches(program, text));
        }

        /// <summary>Un service est reconnu par son nom exact, jamais par une ressemblance.</summary>
        public static KnownProgram? FindService(string serviceName)
            => Services.FirstOrDefault(service =>
                service.Patterns.Any(pattern => serviceName.Equals(pattern, StringComparison.OrdinalIgnoreCase)));

        private static bool Matches(KnownProgram program, string text)
            => program.Patterns.Any(pattern => ContainsWord(text, pattern));

        /// <summary>Le motif doit commencer un mot : « eset » ne reconnaît pas « preset ».</summary>
        private static bool ContainsWord(string text, string pattern)
        {
            for (int start = 0; (start = text.IndexOf(pattern, start, StringComparison.OrdinalIgnoreCase)) >= 0; start++)
            {
                if (start == 0 || !char.IsLetterOrDigit(text[start - 1]) || !char.IsLetterOrDigit(pattern[0]))
                    return true;
            }
            return false;
        }
    }
}
