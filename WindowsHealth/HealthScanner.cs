using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Mène tous les contrôles en parallèle, sans rien modifier. Un contrôle en échec n'arrête pas les autres :
    /// il est listé comme « non vérifié ».
    /// </summary>
    internal static class HealthScanner
    {
        /// <summary>
        /// Interroge Windows Update à part : Microsoft met parfois une minute à répondre, le reste du bilan
        /// n'a pas à l'attendre.
        /// </summary>
        public static Task<UpdateReading> ReadUpdatesAsync() => Run(() =>
        {
            try { return new UpdateReading(UpdateCheck.Read()); }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("health-scan:" + UpdateCheck.Name, $"État de Windows : {UpdateCheck.Name}", ex);
                return UpdateReading.Failed();
            }
        });

        /// <summary>Bilan complet hors Windows Update.</summary>
        public static async Task<HealthReport> ScanAsync(IProgress<ScanProgress>? progress = null)
        {
            var tracker = new ScanTracker(progress);
            var unavailable = new ConcurrentBag<MissedCheck>();

            Task<T?> Read<T>(HealthArea area, string name, Func<T> read) where T : class
            {
                tracker.Add(name, area);
                return Run(() =>
                {
                    var watch = Stopwatch.StartNew();
                    try { return read(); }
                    catch (Exception ex)
                    {
                        AppLog.ErrorOnce("health-scan:" + name, $"État de Windows : {name}", ex);
                        unavailable.Add(new MissedCheck(area, name));
                        return null;
                    }
                    finally { tracker.Finish(name, area, watch); }
                });
            }
            Task<List<HealthFinding>?> Check(HealthArea area, string name, Func<IEnumerable<HealthFinding>> check)
                => Read(area, name, () => check().Select(finding => finding with { Area = area }).ToList());

            Task<List<BlueScreen>?> crashes = Read(HealthArea.Stability, "écrans bleus", EventQueries.BlueScreens);
            Task<List<BootDuration>?> boots = Read(HealthArea.Startup, "durée de démarrage", EventQueries.Boots);
            Task<BootImpact?> impact = Read(HealthArea.Startup, "impact au démarrage", BootImpact.Read);
            Task<List<RunningProgram>?> running = Read(HealthArea.Disk, "programmes ouverts", RunningPrograms.Read);
            Task<List<StartupEntry>?> startup = Read(HealthArea.Startup, "programmes au démarrage", StartupEntries.Read);
            Task<List<ServiceEntry>?> services = Read(HealthArea.Startup, "services", ServiceEntries.ReadAutomatic);
            Task<List<GraphicsFault>?> graphics = Read(HealthArea.Stability, "carte graphique", GraphicsFaults.Read);

            var checks = new List<Task<List<HealthFinding>?>>
            {
                Check(HealthArea.Stability, "fichiers système", WindowsChecks.SystemFiles),
                Check(HealthArea.Updates, "redémarrage en attente", WindowsChecks.Restart),
                Check(HealthArea.Stability, "arrêts brutaux", WindowsChecks.PowerLosses),
                Check(HealthArea.Protection, "antivirus", WindowsChecks.Antivirus),
                Check(HealthArea.Protection, "pare-feu", WindowsChecks.Firewall),
                Check(HealthArea.Protection, "contrôle de compte", WindowsChecks.UserAccountControl),
                Check(HealthArea.Protection, "points de restauration", RestorePoints.Check),
                Check(HealthArea.Disk, "espace disque", WindowsChecks.SystemDriveSpace),
                Check(HealthArea.Disk, "dossiers du disque", BackgroundChecks.RootFolders),
                Check(HealthArea.Junk, "fichiers temporaires", JunkChecks.Temporary),
                Check(HealthArea.Junk, "rapports d'erreur", JunkChecks.ErrorReports),
                Check(HealthArea.Junk, "restes de Windows Update", JunkChecks.UpdateLeftovers),
                Check(HealthArea.Junk, "corbeille", JunkChecks.RecycleBin),
                Check(HealthArea.Junk, "ancienne installation", JunkChecks.OldInstallation),
                // Sans historique lisible, on suppose les images mémoire utiles plutôt que de proposer de les effacer.
                Check(HealthArea.Junk, "images mémoire", () => JunkChecks.MemoryDumps(crashes.Result?.Count ?? 1)),
            };
            tracker.Report();

            var findings = new List<HealthFinding>();
            void Add(HealthArea area, IEnumerable<HealthFinding> items) => findings.AddRange(items.Select(item => item with { Area = area }));

            List<GraphicsFault> faults = await graphics ?? new List<GraphicsFault>();
            if (await crashes is { } blueScreens) Add(HealthArea.Stability, StabilityChecks.BlueScreens(blueScreens, faults));
            Add(HealthArea.Stability, StabilityChecks.Graphics(faults, findings.Any(finding => finding.HowTo == StabilityChecks.Steps("gpu"))));

            List<RunningProgram> open = await running ?? new List<RunningProgram>();
            List<StartupEntry>? entries = await startup;
            if (entries != null) Add(HealthArea.Startup, StartupChecks.Programs(entries, await impact, open));
            if (await services is { } automatic) Add(HealthArea.Startup, StartupChecks.Services(automatic, open));
            Add(HealthArea.Disk, BackgroundChecks.Background(open));
            foreach (List<HealthFinding>? result in await Task.WhenAll(checks))
                if (result != null) findings.AddRange(result);

            List<BootDuration>? durations = await boots;
            await impact;
            return new HealthReport
            {
                Findings = findings.OrderBy(finding => finding.Level).ToList(),
                Unavailable = unavailable.OrderBy(check => check.Name, StringComparer.CurrentCulture).ToList(),
                StartupPrograms = entries?.Count(entry => entry.Enabled) ?? 0,
                BootTime = durations is { Count: > 0 } ? HealthText.Seconds(durations.Average(boot => boot.Seconds)) : "",
                Durations = tracker.Durations,
            };
        }

        /// <summary>
        /// Un fil par contrôle : ils passent leur temps à attendre Windows, et le pool .NET n'en ouvrirait
        /// que quelques-uns à la fois sur un petit processeur.
        /// </summary>
        private static Task<T> Run<T>(Func<T> work)
            => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
