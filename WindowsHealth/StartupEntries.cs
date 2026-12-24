using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    internal enum StartupSource { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder, StoreApp, Task }

    /// <summary>
    /// Programme lancé à l'ouverture de session. <see cref="Id"/> est l'identifiant propre à sa source :
    /// nom de valeur, nom de fichier, chemin de tâche ou clé de l'application.
    /// </summary>
    internal sealed record StartupEntry(
        StartupSource Source, string Id, string Name, string Command, string ExecutablePath, bool Enabled);

    /// <summary>
    /// Lit et modifie le démarrage comme le Gestionnaire des tâches : l'entrée d'origine n'est jamais
    /// supprimée, seul son interrupteur Windows change. C'est donc toujours réversible.
    /// </summary>
    internal static class StartupEntries
    {
        private const string RunPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string Run32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private const string StoreRoot =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        private const int StoreDisabledByUser = 1;
        private const int StoreEnabled = 2;

        public static List<StartupEntry> Read()
        {
            var entries = new List<StartupEntry>();
            ReadRun(entries, StartupSource.UserRun, RunPath);
            ReadRun(entries, StartupSource.MachineRun, RunPath);
            ReadRun(entries, StartupSource.MachineRun32, Run32Path);
            ReadFolder(entries, StartupSource.UserFolder, Environment.SpecialFolder.Startup);
            ReadFolder(entries, StartupSource.CommonFolder, Environment.SpecialFolder.CommonStartup);
            ReadStoreApps(entries);
            entries.AddRange(StartupTasks.Read());
            return entries;
        }

        /// <summary>Désactive l'entrée, relit Windows et retourne l'état précédent pour l'annulation.</summary>
        public static UndoEntry Disable(StartupEntry entry)
        {
            string kind = entry.Source.ToString();
            string? previous;
            switch (entry.Source)
            {
                case StartupSource.Task:
                    StartupTasks.SetEnabled(entry.Id, false);
                    previous = null;
                    break;
                case StartupSource.StoreApp:
                    previous = WriteStoreState(entry.Id, StoreDisabledByUser).ToString();
                    break;
                default:
                    byte[]? before = ReadApproved(entry.Source, entry.Id);
                    WriteApproved(entry.Source, entry.Id, DisabledValue(DateTime.UtcNow));
                    previous = before == null ? null : Convert.ToHexString(before);
                    break;
            }
            return new UndoEntry(kind, entry.Id, entry.Name, previous, DateTime.Now);
        }

        public static void Restore(UndoEntry undo)
        {
            StartupSource source = Enum.Parse<StartupSource>(undo.Kind);
            switch (source)
            {
                case StartupSource.Task:
                    StartupTasks.SetEnabled(undo.Target, true);
                    break;
                case StartupSource.StoreApp:
                    WriteStoreState(undo.Target, int.TryParse(undo.Previous, out int state) ? state : StoreEnabled);
                    break;
                default:
                    WriteApproved(source, undo.Target, undo.Previous == null ? null : Convert.FromHexString(undo.Previous));
                    break;
            }
        }

        /// <summary>Même format que Windows : premier octet impair = désactivé, suivi de la date.</summary>
        internal static byte[] DisabledValue(DateTime utc)
        {
            var value = new byte[12];
            value[0] = 3;
            BitConverter.GetBytes(utc.ToFileTimeUtc()).CopyTo(value, 4);
            return value;
        }

        internal static bool IsEnabledValue(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

        // ── Interrupteur StartupApproved ─────────────────────────────────────

        private static (RegistryHive Hive, string Path) Approved(StartupSource source) => source switch
        {
            StartupSource.UserRun => (RegistryHive.CurrentUser, ApprovedPath + "Run"),
            StartupSource.MachineRun => (RegistryHive.LocalMachine, ApprovedPath + "Run"),
            StartupSource.MachineRun32 => (RegistryHive.LocalMachine, ApprovedPath + "Run32"),
            StartupSource.UserFolder => (RegistryHive.CurrentUser, ApprovedPath + "StartupFolder"),
            StartupSource.CommonFolder => (RegistryHive.LocalMachine, ApprovedPath + "StartupFolder"),
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };

        private static byte[]? ReadApproved(StartupSource source, string name)
        {
            (RegistryHive hive, string path) = Approved(source);
            using RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(path);
            return key?.GetValue(name) as byte[];
        }

        private static void WriteApproved(StartupSource source, string name, byte[]? value)
        {
            (RegistryHive hive, string path) = Approved(source);
            using (RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (RegistryKey key = root.CreateSubKey(path, writable: true))
            {
                if (value == null) key.DeleteValue(name, throwOnMissingValue: false);
                else key.SetValue(name, value, RegistryValueKind.Binary);
            }

            byte[]? actual = ReadApproved(source, name);
            if (value == null ? actual != null : actual == null || !actual.AsSpan().SequenceEqual(value))
                throw new InvalidOperationException("Windows n'a pas conservé le changement.");
        }

        // ── Lecture des sources ──────────────────────────────────────────────

        private static void ReadRun(List<StartupEntry> entries, StartupSource source, string path)
        {
            RegistryHive hive = source == StartupSource.UserRun ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            using RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(path);
            if (key == null) return;

            foreach (string name in key.GetValueNames())
            {
                string command = Convert.ToString(key.GetValue(name)) ?? "";
                if (name.Length == 0 || command.Length == 0) continue;
                entries.Add(new StartupEntry(source, name, name, command,
                    CommandTarget.ExecutablePath(command), IsEnabledValue(ReadApproved(source, name))));
            }
        }

        private static void ReadFolder(List<StartupEntry> entries, StartupSource source, Environment.SpecialFolder folder)
        {
            string path = Environment.GetFolderPath(folder);
            if (!Directory.Exists(path)) return;

            foreach (string file in Directory.EnumerateFiles(path))
            {
                string id = Path.GetFileName(file);
                if (id.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? ResolveShortcut(file)
                    : file;
                entries.Add(new StartupEntry(source, id, Path.GetFileNameWithoutExtension(file), target, target,
                    IsEnabledValue(ReadApproved(source, id))));
            }
        }

        private static string ResolveShortcut(string path)
        {
            object? shell = null;
            object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!);
                shortcut = ((dynamic)shell!).CreateShortcut(path);
                return Convert.ToString(((dynamic)shortcut).TargetPath) ?? "";
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("health-shortcut:" + path, "État de Windows : raccourci illisible", ex);
                return "";
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        // ── Applications du Microsoft Store ──────────────────────────────────

        private static void ReadStoreApps(List<StartupEntry> entries)
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(StoreRoot);
            if (root == null) return;

            foreach (string package in root.GetSubKeyNames())
            {
                using RegistryKey? packageKey = root.OpenSubKey(package);
                if (packageKey == null) continue;
                foreach (string task in packageKey.GetSubKeyNames())
                {
                    using RegistryKey? taskKey = packageKey.OpenSubKey(task);
                    // 0 et 1 : désactivé ; 2 : activé ; au-delà, imposé par une stratégie.
                    if (taskKey?.GetValue("State") is not int state || state > StoreEnabled) continue;
                    string name = package.Split('_')[0];
                    entries.Add(new StartupEntry(StartupSource.StoreApp, package + "\\" + task,
                        name[(name.LastIndexOf('.') + 1)..], package, "", state == StoreEnabled));
                }
            }
        }

        private static int WriteStoreState(string id, int state)
        {
            string path = StoreRoot + "\\" + id;
            int previous;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path, writable: true)
                ?? throw new InvalidOperationException("Application introuvable."))
            {
                previous = key.GetValue("State") as int? ?? StoreEnabled;
            }
            VerifiedRegistry.SetDword(Registry.CurrentUser, path, "State", state);
            return previous;
        }
    }
}
