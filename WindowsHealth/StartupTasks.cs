using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Tâches planifiées déclenchées à l'ouverture de session. Celles de Windows (dossier \Microsoft) et
    /// celle de Tweakly sont ignorées.
    /// </summary>
    internal static class StartupTasks
    {
        private const int TriggerLogon = 9;
        private const int ActionExecute = 0;
        private const int IncludeHidden = 1;

        public static List<StartupEntry> Read()
        {
            var entries = new List<StartupEntry>();
            WithService(service => Walk(service.GetFolder("\\"), entries));
            return entries;
        }

        public static void SetEnabled(string path, bool enabled) => WithService(service =>
        {
            int separator = path.LastIndexOf('\\');
            dynamic folder = service.GetFolder(separator <= 0 ? "\\" : path[..separator]);
            string name = path[(separator + 1)..];
            folder.GetTask(name).Enabled = enabled;
            if ((bool)folder.GetTask(name).Enabled != enabled)
                throw new InvalidOperationException("Windows n'a pas conservé le changement.");
        });

        private static void WithService(Action<dynamic> use)
        {
            object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            try
            {
                ((dynamic)service).Connect();
                use((dynamic)service);
            }
            finally
            {
                Marshal.FinalReleaseComObject(service);
            }
        }

        private static void Walk(dynamic folder, List<StartupEntry> entries)
        {
            foreach (dynamic task in folder.GetTasks(IncludeHidden))
            {
                try { AddIfLogon(task, entries); }
                catch (Exception ex) { AppLog.ErrorOnce("health-task", "État de Windows : tâche planifiée illisible", ex); }
            }
            foreach (dynamic child in folder.GetFolders(0))
            {
                if (!string.Equals((string)child.Path, "\\Microsoft", StringComparison.OrdinalIgnoreCase))
                    Walk(child, entries);
            }
        }

        private static void AddIfLogon(dynamic task, List<StartupEntry> entries)
        {
            string name = task.Name;
            if (name.Equals("Tweakly_AutoStart", StringComparison.OrdinalIgnoreCase)) return;

            dynamic definition = task.Definition;
            bool atLogon = false;
            foreach (dynamic trigger in definition.Triggers)
                atLogon |= (int)trigger.Type == TriggerLogon && (bool)trigger.Enabled;
            if (!atLogon) return;

            foreach (dynamic action in definition.Actions)
            {
                if ((int)action.Type != ActionExecute) continue;
                string executable = CommandTarget.ExecutablePath((string?)action.Path);
                int suffix = name.IndexOf('{');
                entries.Add(new StartupEntry(StartupSource.Task, (string)task.Path,
                    suffix > 0 ? name[..suffix] : name, executable, executable, (bool)task.Enabled));
                return;
            }
        }
    }
}
