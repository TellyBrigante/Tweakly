using System;
using System.Collections.Generic;
using Microsoft.Win32;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record ServiceEntry(string Name, string ImagePath, bool Delayed);

    /// <summary>
    /// Services lancés automatiquement. La correction les passe en démarrage manuel : ils restent installés
    /// et leur logiciel peut toujours les lancer.
    /// </summary>
    internal static class ServiceEntries
    {
        public const string UndoKind = "Service";
        private const string Root = @"SYSTEM\CurrentControlSet\Services\";
        private const int Automatic = 2;
        private const int Manual = 3;

        public static List<ServiceEntry> ReadAutomatic()
        {
            var entries = new List<ServiceEntry>();
            using RegistryKey root = Registry.LocalMachine.OpenSubKey(Root)!;
            foreach (string name in root.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? key = root.OpenSubKey(name);
                    // 0x10 et 0x20 : programme (et non pilote).
                    if (key?.GetValue("Start") is not Automatic || key.GetValue("Type") is not int type || (type & 0x30) == 0) continue;
                    entries.Add(new ServiceEntry(name, Convert.ToString(key.GetValue("ImagePath")) ?? "",
                        key.GetValue("DelayedAutostart") is 1));
                }
                catch (System.Security.SecurityException) { /* service protégé de Windows : hors catalogue */ }
            }
            return entries;
        }

        public static UndoEntry SetManual(ServiceEntry service, string label)
        {
            Configure(service.Name, "demand", Manual);
            return new UndoEntry(UndoKind, service.Name, label, service.Delayed ? "delayed-auto" : "auto", DateTime.Now);
        }

        public static void Restore(UndoEntry undo)
            => Configure(undo.Target, undo.Previous == "delayed-auto" ? "delayed-auto" : "auto", Automatic);

        private static void Configure(string name, string start, int expected)
        {
            ProcessCommandResult result = ProcessCommand.Run(
                WindowsSystemTools.PathFor("sc.exe"), $"config \"{name}\" start= {start}", 15_000);
            if (!result.Success) throw new InvalidOperationException(result.FailureDescription);

            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(Root + name);
            if (key?.GetValue("Start") is not int actual || actual != expected)
                throw new InvalidOperationException("Windows n'a pas conservé le changement.");
        }
    }
}
