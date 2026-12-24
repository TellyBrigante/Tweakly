using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Optimisation_Tool.Helpers;
using Optimisation_Tool.Pages;
using RegistryRepair.Core;
using RegistryRepair.Windows;

internal static class MaintenanceWorkflowTests
{
    private static int _passed;
    private static int _failed;

    internal static async Task<int> RunAsync(string[] args)
    {
        foreach (int state in new[] { 1, 2, 5 })
            await Test("Installer state " + state + " protects the registration", () =>
            {
                var result = (SoftwareResidueProductResult)InvokeStatic(
                    typeof(WindowsSoftwareResiduePathProbe), "ProductStateResult", state)!;
                Check(result.State == SoftwareResidueProductState.Registered, "An advertised or installed product became a residue");
                return Task.CompletedTask;
            });
        foreach (int state in new[] { -2, 0, 3 })
            await Test("Unrecognized installer state " + state + " remains unverified", () =>
            {
                var result = (SoftwareResidueProductResult)InvokeStatic(
                    typeof(WindowsSoftwareResiduePathProbe), "ProductStateResult", state)!;
                Check(result.State == SoftwareResidueProductState.Unknown, "An installer error was treated as absence");
                return Task.CompletedTask;
            });
        await Test("Missing Windows paths are protected without creating a test file", () =>
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Check(windows.Length > 0, "Windows folder unavailable");
            string absent = Path.Combine(windows, "Tweakly-readonly-probe-" + Guid.NewGuid().ToString("N") + ".exe");
            var result = WindowsSoftwareResiduePathProbe.Probe(Residue("system").Address, absent);
            Check(result.State == SoftwareResiduePathState.Unknown, "A missing Windows component became a cleanup candidate");
            return Task.CompletedTask;
        });
        foreach (FileAttributes attributes in new[] { FileAttributes.Directory | FileAttributes.ReparsePoint, FileAttributes.Normal })
            await Test("Redirected or invalid parent prevents a missing-path classification: " + attributes, () =>
            {
                string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
                string path = Path.Combine(root, "Tweakly-probe-simulation", "missing.exe");
                Func<string, FileAttributes> readParent = _ => attributes;
                var result = (SoftwareResiduePathResult)InvokeStatic(typeof(WindowsSoftwareResiduePathProbe), "Missing", path, readParent)!;
                Check(result.State == SoftwareResiduePathState.Unknown, "An unresolved parent became proof of absence");
                return Task.CompletedTask;
            });
        await Test("Inaccessible parent prevents a missing-path classification", () =>
        {
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
            string path = Path.Combine(root, "Tweakly-probe-simulation", "missing.exe");
            Func<string, FileAttributes> readParent = _ => throw new UnauthorizedAccessException("denied");
            var result = (SoftwareResiduePathResult)InvokeStatic(typeof(WindowsSoftwareResiduePathProbe), "Missing", path, readParent)!;
            Check(result.State == SoftwareResiduePathState.Unknown, "Denied parent access became proof of absence");
            return Task.CompletedTask;
        });
        SoftwareResidueFinding[] candidates = [Residue("one"), Residue("two"), Residue("three")];
        await Test("Batch completes in selection order", async () =>
        {
            var seen = new List<string>();
            var result = await PageRegistryInspection.ExecuteResidueBatchAsync(candidates, finding =>
            {
                seen.Add(finding.Address.KeyPath);
                return Task.CompletedTask;
            }, CancellationToken.None);
            Check(seen.SequenceEqual(candidates.Select(item => item.Address.KeyPath)), "Wrong execution order");
            Check(result == new PageRegistryInspection.ResidueBatchResult(3, 0, 0, false, null), "Wrong success counts");
        });
        await Test("Batch stops on first failure and reports remaining keys", async () =>
        {
            int calls = 0;
            var result = await PageRegistryInspection.ExecuteResidueBatchAsync(candidates, _ =>
            {
                if (++calls == 2) throw new IOException("backup failed");
                return Task.CompletedTask;
            }, CancellationToken.None);
            Check(calls == 2 && result.Removed == 1 && result.Failed == 1 && result.Remaining == 1,
                "Failed batch continued or reported wrong counts");
            Check(result.Error == "backup failed", "Failure detail lost");
        });
        await Test("Cancellation before the batch performs no removal", async () =>
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            int calls = 0;
            var result = await PageRegistryInspection.ExecuteResidueBatchAsync(candidates, _ =>
            {
                calls++;
                return Task.CompletedTask;
            }, source.Token);
            Check(calls == 0 && result.Cancelled && result.Remaining == 3, "Cancelled batch performed work");
        });
        await Test("Cancellation finishes the active key without starting the next", async () =>
        {
            using var source = new CancellationTokenSource();
            int calls = 0;
            bool finished = false;
            var result = await PageRegistryInspection.ExecuteResidueBatchAsync(candidates, async _ =>
            {
                calls++;
                source.Cancel();
                await Task.Yield();
                finished = true;
            }, source.Token);
            Check(finished && calls == 1 && result.Removed == 1 && result.Remaining == 2 && result.Cancelled,
                "Cancellation interrupted the active transaction");
        });
        await Test("Batch operations do not overlap", async () =>
        {
            int active = 0, maximum = 0;
            await PageRegistryInspection.ExecuteResidueBatchAsync(candidates, async _ =>
            {
                maximum = Math.Max(maximum, ++active);
                await Task.Delay(5);
                active--;
            }, CancellationToken.None);
            Check(maximum == 1 && active == 0, "Parallel registry operations detected");
        });
        foreach (bool french in new[] { false, true })
        foreach (bool upgrades in new[] { false, true })
            await Test($"Applications reads {(upgrades ? "upgrade" : "list")} columns in {(french ? "French" : "English")}", () =>
            {
                string output = SyntheticWingetTable(french, upgrades);
                var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (upgrades)
                {
                    var result = PageApps.ParseWingetUpgradeResult(0, output);
                    Check(result.Success, "Valid upgrade table was rejected");
                    entries = result.Value;
                }
                else InvokeStatic(typeof(PageApps), "ParseWingetList", output, entries);
                Check(entries.Count == 2, "Wrong number of package IDs");
                Check(entries.GetValueOrDefault(upgrades ? "Microsoft.DotNet.AspNetCore.8" : "Microsoft ASP.NET Core Runtime") ==
                    (upgrades ? "8.0.30" : "Microsoft.DotNet.AspNetCore.8"), "ASP.NET in the display name was read as an ID");
                Check(entries.GetValueOrDefault(upgrades ? "Example.Utility" : "Example Foo.Bar Utility") ==
                    (upgrades ? "v1.1" : "Example.Utility"), "Display name or version was read as an ID");
                return Task.CompletedTask;
            });
        foreach (bool upgrades in new[] { false, true })
        foreach (string language in new[] { "German", "Spanish" })
            await Test($"Applications reads translated {(upgrades ? "upgrade" : "list")} headers in {language}", () =>
            {
                string output = SyntheticWingetTable(false, upgrades);
                if (language == "German")
                    output = output.Replace("Available".PadRight(14), "Verfügbar".PadRight(14)).Replace("Source", "Quelle");
                else
                    output = output.Replace("Name".PadRight(45), "Nombre".PadRight(45))
                        .Replace("Id".PadRight(42), "Identificador".PadRight(42))
                        .Replace("Version".PadRight(14), "Versión".PadRight(14))
                        .Replace("Available".PadRight(14), "Disponible".PadRight(14)).Replace("Source", "Fuente");
                var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (upgrades) entries = PageApps.ParseWingetUpgradeResult(0, output).Value;
                else InvokeStatic(typeof(PageApps), "ParseWingetList", output, entries);
                Check(entries.Count == 2, "Translated headers changed package identification");
                return Task.CompletedTask;
            });
        foreach (string invalid in new[]
        {
            "Git Git.Git 2.0 2.1 winget\n",
            "Name Id Version Available Source\n----------------\nGit Git.Git 2.0 2.1 winget\n",
            SyntheticWingetTable(false, true).Split('\n')[0] + "\n----------------\nGit\n",
            "No installed package has an available upgrade."
        })
            await Test("Applications does not confirm an unrecognized upgrade table", () =>
            {
                Check(!PageApps.ParseWingetUpgradeResult(0, invalid).Success, "Unrecognized output was reported as verified");
                return Task.CompletedTask;
            });
        await Test("Fresh drains completed installer output", () =>
        {
            InvokeStatic(typeof(PageFresh), "WaitForInstallerOutput", Task.FromResult("output"), Task.FromResult("error"), CancellationToken.None, 100);
            return Task.CompletedTask;
        });
        foreach (bool blockedStdout in new[] { false, true })
            await Test("Fresh bounds blocked installer " + (blockedStdout ? "stdout" : "stderr"), () =>
            {
                var blocked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var ready = Task.FromResult("complete");
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    ExpectInstallerOutputError<TimeoutException>(blockedStdout ? blocked.Task : ready,
                        blockedStdout ? ready : blocked.Task, CancellationToken.None, 30);
                    Check(elapsed.Elapsed < TimeSpan.FromSeconds(2), "Blocked output exceeded the test deadline");
                }
                finally { blocked.SetResult(""); }
                return Task.CompletedTask;
            });
        foreach (bool cancelBeforeWait in new[] { false, true })
            await Test("Fresh cancels installer output " + (cancelBeforeWait ? "before" : "during") + " wait", () =>
            {
                var blocked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cancellation = new CancellationTokenSource();
                if (cancelBeforeWait) cancellation.Cancel();
                else cancellation.CancelAfter(30);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    ExpectInstallerOutputError<OperationCanceledException>(blocked.Task, Task.FromResult(""), cancellation.Token, 5_000);
                    Check(elapsed.Elapsed < TimeSpan.FromSeconds(2), "Cancellation waited for the output timeout");
                }
                finally { blocked.SetResult(""); }
                return Task.CompletedTask;
            });
        await Test("Fresh preserves installer output read errors", () =>
        {
            ExpectInstallerOutputError<IOException>(Task.FromException<string>(new IOException("synthetic pipe failure")),
                Task.FromResult(""), CancellationToken.None, 100);
            return Task.CompletedTask;
        });
        await OnUiThread(async () =>
        {
            // WPF queues OnStartup in the constructor; resources are needed, application startup is not.
            DispatcherOperation? startup = null;
            var hooks = Dispatcher.CurrentDispatcher.Hooks;
            DispatcherHookEventHandler captureStartup = (_, e) =>
            {
                if (e.Operation.Priority == DispatcherPriority.Send) startup = e.Operation;
            };
            hooks.OperationPosted += captureStartup;
            Optimisation_Tool.App app;
            try { app = new Optimisation_Tool.App(); }
            finally { hooks.OperationPosted -= captureStartup; }
            Check(startup?.Abort() == true, "Application startup was not isolated");
            app.InitializeComponent();
            await Test("Registry selection excludes unverified entries", () =>
            {
                var page = RegistryPage(candidates.Append(Residue("unknown", SoftwareResidueState.Unverifiable))
                    .Append(Residue("registered", SoftwareResidueState.InstallerRegistrationPresent)).ToArray());
                Check(Field<System.Collections.IDictionary>(page, "_residueSelections").Count == 3,
                    "An unverified entry became selectable");
                Check(Control<TextBlock>(page, "TxtResidueSelection").Text.StartsWith("0 sélectionné(s) / 3"), "Incorrect available count");
                return Task.CompletedTask;
            });
            await Test("Every unclassified registration retains its address and reason", () =>
            {
                var unknown = new[]
                {
                    Residue("installer", SoftwareResidueState.Unverifiable) with
                    { Evidence = ["Installer-managed or system entry: product ownership must be verified separately."] },
                    Residue("metadata", SoftwareResidueState.Unverifiable) with
                    { Evidence = ["Installation location or uninstall command is missing, malformed or ambiguous."] },
                };
                var page = RegistryPage(unknown);
                var panel = Control<StackPanel>(page, "ResultsPanel");
                var card = panel.Children.OfType<Border>().Single();
                var content = (StackPanel)card.Child;
                var expander = content.Children.OfType<Expander>().Single();
                var details = (TextBox)expander.Content;
                Check(details.IsReadOnly && !expander.IsExpanded, "Details are editable or expanded by default");
                Check(unknown.All(item => details.Text.Contains(item.Address.KeyPath)), "Some registrations were hidden");
                Check(details.Text.Contains("appartenance non confirmée") && details.Text.Contains("commande de désinstallation"),
                    "Individual reasons were lost");
                Check(Field<System.Collections.IDictionary>(page, "_residueSelections").Count == 0,
                    "Displaying details enabled removal");
                return Task.CompletedTask;
            });
            await Test("Residue summary separates installer registrations from cleanup candidates", () =>
            {
                var residues = candidates.Append(Residue("registered", SoftwareResidueState.InstallerRegistrationPresent))
                    .Append(Residue("present", SoftwareResidueState.ReferencedPathPresent))
                    .Append(Residue("unknown", SoftwareResidueState.Unverifiable)).ToArray();
                string summary = (string)InvokeStatic(typeof(PageRegistryInspection), "ResidueScanSummary", (object)residues)!;
                Check(summary.StartsWith("3 résidu(s) potentiel(s)") && summary.Contains("1 enregistrement(s) Windows Installer confirmé(s)") &&
                    summary.Contains("1 référence(s) présente(s)") && summary.Contains("1 entrée(s) non classée(s)"), "Summary mixes unrelated states");
                return Task.CompletedTask;
            });
            await Test("Select all and deselect all work with mixed selection", () =>
            {
                var page = RegistryPage(candidates);
                var choices = Field<Dictionary<string, CheckBox>>(page, "_residueSelections").Values.ToArray();
                choices[0].IsChecked = true;
                var all = Control<CheckBox>(page, "ChkAllResidues");
                Check(all.IsChecked is null, "Partial selection not represented");
                all.IsChecked = true;
                Check(choices.All(item => item.IsChecked == true), "Select all failed");
                all.IsChecked = false;
                Check(choices.All(item => item.IsChecked == false), "Deselect all failed");
                return Task.CompletedTask;
            });
            await Test("Removed entries are deselected and cannot be cleaned twice", () =>
            {
                var page = RegistryPage(candidates);
                var buttons = Field<Dictionary<string, Button>>(page, "_residueButtons").Values.ToArray();
                var choices = Field<Dictionary<string, CheckBox>>(page, "_residueSelections").Values.ToArray();
                choices[0].IsChecked = true;
                Type state = buttons[0].Tag.GetType();
                buttons[0].Tag = Activator.CreateInstance(state, candidates[0], Guid.NewGuid())!;
                Invoke(page, "UpdateResidueSelection");
                Check(!choices[0].IsEnabled && choices[0].IsChecked == false, "Removed entry remained selected");
                Check(Control<TextBlock>(page, "TxtResidueSelection").Text.Contains("/ 2 résidu(s)"), "Remaining count not updated");
                buttons[0].Tag = Activator.CreateInstance(state, candidates[0], null)!;
                Invoke(page, "UpdateResidueSelection");
                Check(choices[0].IsEnabled, "Restored entry cannot be selected");
                return Task.CompletedTask;
            });
            await Test("Registry actions are disabled during a batch", () =>
            {
                var page = RegistryPage(candidates);
                Control<CheckBox>(page, "ChkAllResidues").IsChecked = true;
                SetField(page, "_removalRunning", true);
                Invoke(page, "UpdateResidueSelection");
                Check(!Control<Button>(page, "BtnCleanResidues").IsEnabled, "Another batch remains enabled");
                Check(Field<Dictionary<string, CheckBox>>(page, "_residueSelections").Values.All(item => !item.IsEnabled), "Selection remains editable");
                Check(Field<Dictionary<string, Button>>(page, "_residueButtons").Values.All(item => !item.IsEnabled), "Single-key actions remain enabled");
                return Task.CompletedTask;
            });
            await Test("Cleanup resets its busy state after a fault before any cleanup", () =>
            {
                var page = new PageNettoyage(null!);
                foreach (string name in new[] { "ChkTemp", "ChkSystemTemp", "ChkPrefetch", "ChkDXCache", "ChkNvCache", "ChkTrimSSD", "ChkEventLogs", "ChkResidues" })
                    Control<CheckBox>(page, name).IsChecked = name == "ChkTemp";
                Invoke(page, "BtnLancer_Click", Control<Button>(page, "BtnLancer"), new RoutedEventArgs());
                Check(!Field<bool>(page, "_isRunning") && Control<Button>(page, "BtnLancer").IsEnabled, "Cleanup stayed locked");
                Check(Control<TextBlock>(page, "TxtLastSummary").Text.StartsWith("Nettoyage interrompu"), "Fault was presented as success");
                return Task.CompletedTask;
            });
            await Test("Fresh rejects a second operation and blocks mode switching", () =>
            {
                var page = new PageFresh(null!, startScan: false);
                Check(page.TryBeginOperation() && !page.TryBeginOperation(), "Operation ownership is not exclusive");
                Invoke(page, "BtnModeRestore_Click", Control<Button>(page, "BtnModeRestore"), new RoutedEventArgs());
                Check(Field<object>(page, "_mode").ToString() == "Save", "Mode changed during operation");
                Check(!Control<Button>(page, "BtnModeRestore").IsEnabled && !Control<Button>(page, "BtnPickZip").IsEnabled, "Navigation stayed enabled");
                page.EndOperation();
                Check(Control<Button>(page, "BtnModeRestore").IsEnabled && page.TryBeginOperation(), "Operation stayed locked");
                page.EndOperation();
                return Task.CompletedTask;
            });
            await Test("Fresh selection changes cannot re-enable a busy operation", () =>
            {
                var page = new PageFresh(null!, startScan: false);
                page.TryBeginOperation();
                Field<ObservableCollection<FreshAppItem>>(page, "_saveItems").Add(new FreshAppItem { Name = "Test", IsSelected = true });
                Field<ObservableCollection<FreshAppItem>>(page, "_restoreItems").Add(new FreshAppItem { Name = "Test", IsSelected = true });
                Check(!Control<Button>(page, "BtnDownload").IsEnabled && !Control<Button>(page, "BtnInstall").IsEnabled, "Selection bypassed busy guard");
                page.EndOperation();
                Check(Control<Button>(page, "BtnDownload").IsEnabled && Control<Button>(page, "BtnInstall").IsEnabled, "Selection not restored after operation");
                return Task.CompletedTask;
            });
            await Test("Fresh ignores competing scan, read and install requests", async () =>
            {
                var page = new PageFresh(null!, startScan: false);
                page.TryBeginOperation();
                await (Task)Invoke(page, "StartScanAsync")!;
                await (Task)Invoke(page, "ReadZipAsync")!;
                Invoke(page, "BtnInstall_Click", Control<Button>(page, "BtnInstall"), new RoutedEventArgs());
                Check(Field<bool>(page, "_operationRunning") && Field<object?>(page, "_cts") is null, "Competing request took ownership");
                page.EndOperation();
            });
            await Test("Fresh keeps the ZIP read error visible and unlocks", async () =>
            {
                var page = new PageFresh(null!, startScan: false);
                SetField(page, "_zipPath", Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".zip"));
                await (Task)Invoke(page, "ReadZipAsync")!;
                Check(!Field<bool>(page, "_operationRunning") && Control<Button>(page, "BtnPickZip").IsEnabled, "ZIP read error left the page locked");
                Check(Field<int>(page, "_step") == 1, "Read failure did not return to ZIP selection");
                Check(Control<TextBlock>(page, "TxtHint").Text.StartsWith("Erreur :"), "ZIP failure message was overwritten");
            });
            foreach (string state in new[] { "_loading", "_updating", "_uninstalling" })
                await Test("Applications blocks competing actions during " + state, async () =>
                {
                    var item = new AppItem { Name = "Synthetic", UpdateStatus = UpdateStatus.UpdateAvailable };
                    var page = ApplicationsPage(item);
                    SetField(page, state, true);
                    Control<DataGrid>(page, "DgApps").SelectedItem = item;
                    Control<TextBox>(page, "TxtSearch").Text = "sentinel";
                    int calls = 0;
                    await (Task)Invoke(page, "LoadAppsAsync", new Func<List<AppItem>>(() => { calls++; return []; }), new Action<string>(_ => { }))!;
                    await (Task)Invoke(page, "UninstallAppAsync", item, new Func<AppItem, bool>(_ => { calls++; return true; }), new Action<string>(_ => { }))!;
                    Invoke(page, "BtnRefresh_Click", Control<Button>(page, "BtnRefresh"), new RoutedEventArgs());
                    Invoke(page, "BtnUpdateOne_Click", new Button { Tag = item }, new RoutedEventArgs());
                    Invoke(page, "BtnUpdateAll_Click", Control<Button>(page, "BtnUpdateAll"), new RoutedEventArgs());
                    Check(calls == 0 && Field<object?>(page, "_updateCts") is null, "Competing action performed work");
                    Check(!Control<Button>(page, "BtnDesinstaller").IsEnabled, "Selection re-enabled uninstall during an operation");
                    Check(Control<TextBox>(page, "TxtSearch").Text == "sentinel" && Field<ObservableCollection<AppItem>>(page, "_apps").Contains(item), "Competing refresh modified the list");
                });
            await Test("Applications releases loading state and shows a read failure", async () =>
            {
                var page = ApplicationsPage(new AppItem { Name = "Synthetic" });
                int calls = 0;
                for (int attempt = 0; attempt < 2; attempt++)
                    await (Task)Invoke(page, "LoadAppsAsync", new Func<List<AppItem>>(() => { calls++; throw new IOException("synthetic read failure"); }), new Action<string>(_ => { }))!;
                Check(calls == 2 && !Field<bool>(page, "_loading") && Control<Button>(page, "BtnRefresh").IsEnabled, "Read failure prevents a retry");
                Check(Control<TextBlock>(page, "TxtStatus").Text.Contains("synthetic read failure"), "Read error was hidden");
            });
            foreach (string outcome in new[] { "success", "refused", "exception" })
                await Test("Applications resets controls after simulated uninstall " + outcome, async () =>
                {
                    var item = new AppItem { Name = "Synthetic" };
                    var page = ApplicationsPage(item);
                    Field<ObservableCollection<AppItem>>(page, "_apps").Add(new AppItem { Name = "Other", UpdateStatus = UpdateStatus.UpdateAvailable });
                    Control<DataGrid>(page, "DgApps").SelectedItem = item;
                    int calls = 0;
                    await (Task)Invoke(page, "UninstallAppAsync", item, new Func<AppItem, bool>(_ =>
                    {
                        calls++;
                        if (outcome == "exception") throw new IOException("synthetic uninstall failure");
                        return outcome == "success";
                    }), new Action<string>(_ => { }))!;
                    Check(calls == 1 && !Field<bool>(page, "_uninstalling"), "Uninstall state remained busy");
                    Check(Field<ObservableCollection<AppItem>>(page, "_apps").Contains(item) == (outcome != "success"), "Failed uninstall removed the application from the list");
                    Check(Control<Button>(page, "BtnRefresh").IsEnabled && Control<Button>(page, "BtnUpdateAll").IsEnabled, "Uninstall did not restore controls");
                    Check(outcome != "exception" || Control<TextBlock>(page, "TxtStatus").Text.Contains("synthetic uninstall failure"), "Uninstall error was hidden");
                });
            await Test("Cleanup invalidates failed estimates and permits a later calculation", async () =>
            {
                var page = new PageNettoyage(null!);
                int calls = 0;
                await (Task)Invoke(page, "RefreshEstimatesAsync", true, new Func<string, CleanupEstimateResult>(_ =>
                {
                    if (++calls == 2) throw new IOException("synthetic estimate failure");
                    return new CleanupEstimateResult { Bytes = 123, Files = 1 };
                }))!;
                Check(Field<System.Collections.IDictionary>(page, "_estimates").Count == 0, "Stale estimates survived failure");
                Check(Control<TextBlock>(page, "StatusText").Text.Contains("synthetic estimate failure"), "Estimate error was hidden");
                Check(Control<TextBlock>(page, "TxtTempStep").Text == "Estimation indisponible", "Failed estimate still presents a size");
                await ((Task)Invoke(page, "RefreshEstimatesAsync", true, new Func<string, CleanupEstimateResult>(_ => new() { Bytes = 456, Files = 1 }))!).WaitAsync(TimeSpan.FromSeconds(5));
                Check(Field<System.Collections.IDictionary>(page, "_estimates").Count == 6, "Estimate lock was not released");
            });
            await Test("Cleanup estimate errors do not overwrite an active cleanup", async () =>
            {
                var page = new PageNettoyage(null!);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var release = new ManualResetEventSlim();
                Task estimate = (Task)Invoke(page, "RefreshEstimatesAsync", true, new Func<string, CleanupEstimateResult>(_ =>
                {
                    started.SetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                    throw new IOException("synthetic concurrent estimate failure");
                }))!;
                try
                {
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    SetField(page, "_isRunning", true);
                    Control<TextBlock>(page, "TxtTempStep").Text = "Nettoyage en cours";
                }
                finally { release.Set(); await estimate; }
                Check(Control<TextBlock>(page, "TxtTempStep").Text == "Nettoyage en cours", "Estimate overwrote cleanup progress");
            });
            const string validPack = "{\"apps\":[{\"name\":\"A\",\"wingetId\":\"Git.Git\",\"source\":\"winget\"}]}";
            foreach (string json in new[] { "not JSON", "null", "{\"apps\":null}", "{\"apps\":[null]}",
                "{\"apps\":[{\"name\":\"A\",\"wingetId\":\"Git.Git\"},{\"name\":\"B\",\"wingetId\":\"bad id\"}]}",
                "{\"apps\":[{\"name\":\"A\",\"wingetId\":\"Git.Git\",\"source\":\"untrusted\"}]}" })
                await Test("Fresh refuses invalid manifest without keeping partial rows: " + json[..Math.Min(24, json.Length)], async () =>
                {
                    string zipPath = CreateManifestZip(json);
                    string validZip = CreateManifestZip(validPack);
                    try
                    {
                        var page = new PageFresh(null!, startScan: false);
                        SetField(page, "_zipPath", zipPath);
                        await (Task)Invoke(page, "ReadZipAsync")!;
                        Check(Field<ObservableCollection<FreshAppItem>>(page, "_restoreItems").Count == 0 && Field<int>(page, "_step") == 1, "Invalid pack left usable rows");
                        Check(Control<TextBlock>(page, "TxtHint").Text.StartsWith("Erreur :") && !Control<Button>(page, "BtnInstall").IsEnabled, "Invalid pack is presented as ready");
                        SetField(page, "_zipPath", validZip);
                        await (Task)Invoke(page, "ReadZipAsync")!;
                        Check(Field<ObservableCollection<FreshAppItem>>(page, "_restoreItems").Single().WingetId == "Git.Git" && Field<int>(page, "_step") == 3, "A valid pack cannot be read after failure");
                    }
                    finally { File.Delete(zipPath); File.Delete(validZip); }
                });
            await Test("Workflow tests never start the real application", () =>
            {
                Check(app.Windows.Count == 0, "Tests opened an application window");
                return Task.CompletedTask;
            });
            string? renderDirectory = Option(args, "--render-directory");
            if (renderDirectory is not null)
            {
                Directory.CreateDirectory(renderDirectory);
                foreach (bool light in new[] { false, true })
                foreach (int width in new[] { 640, 1180 })
                    await Test($"Registry toolbar renders at {width}px in {(light ? "light" : "dark")}", () =>
                    {
                        ThemeManager.Apply(light ? ThemeManager.Mode.Light : ThemeManager.Mode.Dark);
                        var page = RegistryPage(candidates);
                        Control<CheckBox>(page, "ChkAllResidues").IsChecked = true;
                        Control<TextBlock>(page, "TxtResidueBatchResult").Text = "Interrompu : 1 supprimé(s), 1 échec(s), 1 non traité(s). Sauvegarde conservée.";
                        var host = new Border { Child = page, Width = width, Height = 950 };
                        host.SetResourceReference(Border.BackgroundProperty, "ThBg");
                        host.Measure(new Size(width, 950));
                        host.Arrange(new Rect(0, 0, width, 950));
                        host.UpdateLayout();
                        var toolbar = Control<StackPanel>(page, "ResidueBatchSection");
                        Check(toolbar.ActualWidth > 0 && toolbar.ActualWidth <= width, "Invalid toolbar framing");
                        foreach (FrameworkElement item in ((WrapPanel)toolbar.Children[0]).Children)
                        {
                            Point position = item.TranslatePoint(new Point(0, 0), toolbar);
                            Check(position.X >= 0 && position.X + item.ActualWidth <= toolbar.ActualWidth + 1,
                                "Toolbar control exceeds the available width");
                        }
                        var bitmap = new RenderTargetBitmap(width, 950, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(host);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(renderDirectory, $"registry-batch-{width}-{(light ? "light" : "dark")}.png"));
                        encoder.Save(file);
                        return Task.CompletedTask;
                    });
                foreach (bool light in new[] { false, true })
                foreach (int width in new[] { 640, 1180 })
                    await Test($"Unclassified registry details render at {width}px in {(light ? "light" : "dark")}", () =>
                    {
                        ThemeManager.Apply(light ? ThemeManager.Mode.Light : ThemeManager.Mode.Dark);
                        var unknown = Enumerable.Range(0, 561).Select(index =>
                            Residue("former-application-" + index, SoftwareResidueState.Unverifiable) with
                            { Evidence = ["Installation location or uninstall command is missing, malformed or ambiguous."] }).ToArray();
                        var page = RegistryPage(unknown);
                        Control<TextBlock>(page, "TxtScanTitle").Text = "1 constat à examiner";
                        Control<TextBlock>(page, "TxtScanStage").Text = "7 zones analysées · aucune valeur modifiée\n" +
                            (string)InvokeStatic(typeof(PageRegistryInspection), "ResidueScanSummary", (object)unknown)!;
                        var card = Control<StackPanel>(page, "ResultsPanel").Children.OfType<Border>().Single();
                        var expander = ((StackPanel)card.Child).Children.OfType<Expander>().Single();
                        expander.IsExpanded = true;
                        var host = new Border { Child = page, Width = width, Height = 950 };
                        host.SetResourceReference(Border.BackgroundProperty, "ThBg");
                        host.Measure(new Size(width, 950));
                        host.Arrange(new Rect(0, 0, width, 950));
                        host.UpdateLayout();
                        var details = (TextBox)expander.Content;
                        Check(details.ActualWidth > 0 && details.ActualWidth <= width &&
                            details.ActualHeight > 0 && details.ActualHeight <= 301, "Details exceed the available frame");
                        Check(details.Text.Contains(unknown[^1].Address.KeyPath), "Large detail list lost its last entry");
                        Check(Control<StackPanel>(page, "ResidueBatchSection").Visibility == Visibility.Collapsed,
                            "Unclassified entries exposed cleanup controls");
                        var bitmap = new RenderTargetBitmap(width, 950, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(host);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(renderDirectory, $"registry-details-{width}-{(light ? "light" : "dark")}.png"));
                        encoder.Save(file);
                        return Task.CompletedTask;
                    });
            }
        });
        Console.WriteLine($"Maintenance workflows: {_passed} passed, {_failed} failed. No real registry removal or software installation.");
        return _failed == 0 ? 0 : 1;
    }

    private static PageRegistryInspection RegistryPage(SoftwareResidueFinding[] residues)
    {
        var page = new PageRegistryInspection();
        Invoke(page, "RegisterRemovableResidues", (object)residues);
        var findings = (IEnumerable<RegistryInspectionFinding>)InvokeStatic(typeof(PageRegistryInspection), "VisibleResidueFindings", (object)residues)!;
        Invoke(page, "RenderResults", (object)findings.ToArray());
        return page;
    }

    private static SoftwareResidueFinding Residue(string name, SoftwareResidueState state = SoftwareResidueState.PotentialResidue) => new(
        new RegistryAddress(RegistryHiveId.CurrentUser, RegistryViewId.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name + ".exe", ""),
        state, ["Synthetic missing path"], new Uri("https://learn.microsoft.com/windows/win32/shell/app-registration"));

    private static void ExpectInstallerOutputError<TException>(
        Task<string> stdout, Task<string> stderr, CancellationToken cancellation, int timeoutMs)
        where TException : Exception
    {
        try { InvokeStatic(typeof(PageFresh), "WaitForInstallerOutput", stdout, stderr, cancellation, timeoutMs); }
        catch (TargetInvocationException exception) when (exception.InnerException is TException) { return; }
        throw new InvalidOperationException("Expected " + typeof(TException).Name);
    }

    private static string SyntheticWingetTable(bool french, bool upgrades)
    {
        string Row(string name, string id, string version, string available) =>
            name.PadRight(45) + id.PadRight(42) + version.PadRight(14) +
            (upgrades ? available.PadRight(14) : "") + "winget\n";
        string header = (french ? "Nom" : "Name").PadRight(45) + "Id".PadRight(42) + "Version".PadRight(14) +
            (upgrades ? (french ? "Disponible" : "Available").PadRight(14) : "") + "Source\n";
        return header + new string('-', header.Length - 1) + "\n" +
            Row("Microsoft ASP.NET Core Runtime", "Microsoft.DotNet.AspNetCore.8", "< 8.0.30", "8.0.30") +
            Row("Example Foo.Bar Utility", "Example.Utility", "v1.0", "v1.1");
    }

    private static PageApps ApplicationsPage(AppItem item)
    {
        var page = new PageApps(null!);
        var items = Field<ObservableCollection<AppItem>>(page, "_apps");
        items.Add(item);
        SetField(page, "_view", System.Windows.Data.CollectionViewSource.GetDefaultView(items));
        Control<DataGrid>(page, "DgApps").ItemsSource = items;
        return page;
    }

    private static string CreateManifestZip(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), "Tweakly-manifest-test-" + Guid.NewGuid().ToString("N") + ".zip");
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
        writer.Write(json);
        return path;
    }

    private static async Task Test(string name, Func<Task> action)
    {
        try { await action(); _passed++; Console.WriteLine("PASS " + name); }
        catch (Exception exception) { _failed++; Console.WriteLine("FAIL " + name + ": " + exception); }
    }

    private static Task OnUiThread(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.SetResult(); }
                catch (Exception exception) { completion.SetException(exception); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static T Control<T>(FrameworkElement page, string name) where T : FrameworkElement => (T)page.FindName(name);
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
    private static object? Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static object? InvokeStatic(Type type, string name, params object[] args) => type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static string? Option(string[] args, string name) => Array.IndexOf(args, name) is int index && index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
