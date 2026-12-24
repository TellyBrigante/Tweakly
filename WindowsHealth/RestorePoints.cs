using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Présence d'un point de restauration et création du premier, par l'interface officielle de Windows.</summary>
    internal static class RestorePoints
    {
        public const string FindingId = "restore";
        private const string Scope = @"root\default";
        private const uint ModifySettings = 12;
        private const uint BeginSystemChange = 100;

        public static IEnumerable<HealthFinding> Check()
        {
            yield return Count() > 0
                ? new HealthFinding(FindingId, HealthLevel.Ok, "Point de restauration", "")
                : new HealthFinding(FindingId, HealthLevel.Advice, "Aucun point de restauration",
                    "Si une mise à jour ou un pilote casse Windows, tu ne pourras pas revenir en arrière.")
                {
                    HowTo = "Activer la protection du disque de Windows et créer un premier point, avant les autres corrections. Cela occupe quelques gigaoctets.",
                    OpenTarget = "SystemPropertiesProtection.exe",
                    OpenLabel = "Réglage Windows",
                    Fix = new HealthFix("Point de restauration", Recommended: true, FixKind.Protect, Create),
                };
        }

        private static int Count()
        {
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT SequenceNumber FROM SystemRestore");
            using ManagementObjectCollection results = searcher.Get();
            return results.Count;
        }

        private static HealthFixResult Create()
        {
            using var restore = new ManagementClass(Scope, "SystemRestore", null);
            Invoke(restore, "Enable", ("Drive", Path.GetPathRoot(Environment.SystemDirectory)!), ("WaitTillEnabled", true));
            Invoke(restore, "CreateRestorePoint", ("Description", "Tweakly : avant corrections"),
                ("RestorePointType", ModifySettings), ("EventType", BeginSystemChange));

            // Windows peut répondre « réussi » sans rien créer : seul le point relu fait foi.
            var watch = Stopwatch.StartNew();
            while (Count() == 0)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(30))
                    return new HealthFixResult(false, "Point de restauration : Windows n'en a créé aucun, passe par « Réglage Windows »");
                Thread.Sleep(1000);
            }
            return new HealthFixResult(true, "Point de restauration créé");
        }

        private static void Invoke(ManagementClass restore, string method, params (string Name, object Value)[] arguments)
        {
            using ManagementBaseObject input = restore.GetMethodParameters(method);
            foreach ((string name, object value) in arguments) input[name] = value;
            using ManagementBaseObject output = restore.InvokeMethod(method, input, null);
            uint code = Convert.ToUInt32(output["ReturnValue"]);
            if (code != 0) throw new InvalidOperationException($"{method} : Windows a renvoyé le code {code}");
        }
    }
}
