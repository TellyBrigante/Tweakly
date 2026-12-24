using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Optimisation_Tool.Helpers;
using Optimisation_Tool.Pages;
using Optimisation_Tool.WindowsHealth;

/// <summary>
/// Bilan « État de Windows ». Les tests n'utilisent que des dossiers temporaires et des données fictives.
/// « --windows-health-scan » affiche le bilan réel du PC, sans rien modifier.
/// </summary>
internal static class WindowsHealthTests
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    internal static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "tweakly-health-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Regressions(root);
            Commands(root);
            Catalogue();
            Impact();
            Junk(Path.Combine(root, "junk"));
            Journal(Path.Combine(root, "journal.json"));
            Fixes(Path.Combine(root, "fixes.json"));
            Findings();
            Areas();
            Progress();
            Stability();
            RealTimes();
        }
        finally { Directory.Delete(root, recursive: true); }

        foreach (string failure in Failures) Console.Error.WriteLine("ÉCHEC " + failure);
        Console.WriteLine($"Windows health tests: {_passed} passed, {Failures.Count} failed");
        return Failures.Count == 0 ? 0 : 1;
    }

    // ── Défauts corrigés en v1.5.4 ───────────────────────────────────────────
    private static void Regressions(string root)
    {
        string script = UpdatePackageValidator.BuildUpdaterScript(@"C:\Users\Rémy\T", @"D:\Été\Tweakly", @"D:\Été\Tweakly\Tweakly.exe");
        Check("updater : UTF-8 activé avant tout chemin", script.StartsWith("@echo off\r\nchcp 65001 >nul\r\n"));

        Check("température GPU décimale", HealthCheck.TryParseGpuTemperature("51.64", out int decimalValue) && decimalValue == 52);
        Check("température GPU entière", HealthCheck.TryParseGpuTemperature(" 51 ", out int integer) && integer == 51);
        foreach (string? invalid in new[] { null, "", "N/A", "0", "151", "51,64,3" })
            Check($"température GPU refusée : {invalid}", !HealthCheck.TryParseGpuTemperature(invalid, out _));

        Check("TOKEN_PRIVILEGES : LUID à l'offset 4", (int)Marshal.OffsetOf<MemoryCleaner.TokenPrivileges>("Luid") == 4);
        Check("TOKEN_PRIVILEGES : 16 octets", Marshal.SizeOf<MemoryCleaner.TokenPrivileges>() == 16);

        foreach (string name in new[] { "System", "Application", "Security", "Microsoft-Windows-Diagnostics-Performance/Operational",
            "Microsoft-Windows-Diagnostics-Performance%4Operational", "Microsoft-Windows-Kernel-WHEA/Errors", "Microsoft-Windows-WER-SystemErrorReporting/Operational" })
            Check("journal conservé : " + name, CleanupOperations.IsProtectedEventLog(name));
        foreach (string name in new[] { "Microsoft-Windows-Bits-Client/Operational", "System2", "Microsoft-Windows-WERfoo/Operational" })
            Check("journal secondaire : " + name, !CleanupOperations.IsProtectedEventLog(name));

        // Cause du plantage à la fermeture : le nettoyage effaçait les DLL extraites par .NET.
        string temp = Path.Combine(root, "temp");
        string runtime = Write(Path.Combine(temp, ".net", "Tweakly", "x", "native.dll"), 10, 90);
        string junk = Write(Path.Combine(temp, "vieux.tmp"), 10, 90);
        Check("estimation sans les DLL .NET", CleanupOperations.EstimateFolder(temp).Files == 1);
        CleanupOperations.CleanFolder(temp);
        Check("nettoyage : DLL .NET conservées", File.Exists(runtime));
        Check("nettoyage : temporaire supprimé", !File.Exists(junk));

        Check("badge : aucun incident", PageAccueil.DescribeHealthBadge(0, 0).Role == "ThOk");
        Check("badge : incidents mineurs signalés", PageAccueil.DescribeHealthBadge(0, 12) == ("ThWarn", "12 incidents mineurs"));
        Check("badge : incident critique", PageAccueil.DescribeHealthBadge(1, 12) == ("ThCrit", "1 incident critique"));
        Check("Program Files protégé", !FolderWriteAccess.IsWritableWithoutElevation(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Check("dossier utilisateur modifiable", FolderWriteAccess.IsWritableWithoutElevation(root));
    }

    private static void Commands(string root)
    {
        Equal("commande entre guillemets", @"C:\Program Files\A\a.exe", CommandTarget.ExecutablePath("\"C:\\Program Files\\A\\a.exe\" --min"));
        Equal("commande sans guillemets avec espaces", @"C:\Program Files\A\a.exe", CommandTarget.ExecutablePath(@"C:\Program Files\A\a.exe -x"));
        Equal("commande vide", "", CommandTarget.ExecutablePath(" "));
        Equal("variable d'environnement", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "a.exe"),
            CommandTarget.ExecutablePath(@"%windir%\a.exe"), ignoreCase: true);

        Check("programme absent reconnu", CommandTarget.IsProvablyMissing(Path.Combine(root, "absent", "a.exe")));
        Check("programme présent", !CommandTarget.IsProvablyMissing(Environment.ProcessPath!));
        Check("chemin relatif : pas de conclusion", !CommandTarget.IsProvablyMissing("a.exe"));
        Check("chemin réseau : pas de conclusion", !CommandTarget.IsProvablyMissing(@"\\serveur\a.exe"));

        Check("démarrage depuis Temp suspect", StartupChecks.SuspiciousLocation(Path.Combine(Path.GetTempPath(), "x", "a.exe")) != null);
        Check("démarrage depuis Public suspect", StartupChecks.SuspiciousLocation(@"C:\Users\Public\a.exe") != null);
        Check("Program Files normal", StartupChecks.SuspiciousLocation(@"C:\Program Files\A\a.exe") == null);
        Check("dossier de logiciel dans AppData normal", StartupChecks.SuspiciousLocation(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord", "Discord.exe")) == null);
    }

    private static void Catalogue()
    {
        void Verdict(string name, string command, StartupVerdict? expected)
            => Check($"catalogue : {name}", KnownPrograms.Find(name, command)?.Verdict == expected);

        Verdict("SecurityHealth", @"C:\WINDOWS\system32\SecurityHealthSystray.exe", StartupVerdict.Keep);
        Verdict("RtkAudUService", @"C:\Windows\RtkAudUService64.exe", StartupVerdict.Keep);
        Verdict("MSIAfterburner", @"C:\Program Files (x86)\MSI Afterburner\MSIAfterburner.exe", StartupVerdict.Keep);
        Verdict("Mozilla-Firefox-308046B0AF4A39CB", @"C:\Program Files\Mozilla Firefox\firefox.exe -os-autostart", StartupVerdict.Unneeded);
        Verdict("Steam", @"C:\Program Files (x86)\Steam\steam.exe -silent", StartupVerdict.Unneeded);
        Verdict("Discord", @"C:\Users\a\AppData\Local\Discord\Update.exe --processStart Discord.exe", StartupVerdict.Depends);
        Verdict("LGHUB", @"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe", StartupVerdict.Depends);
        Verdict("Inconnu", @"C:\Program Files\Inconnu\inconnu.exe", null);
        Verdict("Preset Manager", @"C:\Program Files\Preset\preset.exe", null);              // contient « eset »
        Verdict("Outil", @"C:\Users\Discord\AppData\Local\Outil\outil.exe", null);           // nom de compte trompeur
        Check("service exact", KnownPrograms.FindService("TeamViewer")?.Verdict == StartupVerdict.Depends);
        Check("service ressemblant ignoré", KnownPrograms.FindService("TeamViewerLike") == null);
        try { ServiceEntries.Restore(new UndoEntry("Service", "TweaklyServiceInexistant", "", "auto", DateTime.Now)); Check("service absent : échec signalé", false); }
        catch (InvalidOperationException) { Check("service absent : échec signalé", true); }
        Check("service Windows ignoré", KnownPrograms.FindService("WinDefend") == null);
    }

    private static void Impact()
    {
        const string boot = """
            <StartupData>
              <Process Name="C:\Program Files\Tray\tray.exe" PID="1"><StartTime>a</StartTime><CpuUsage>1000000</CpuUsage><DiskUsage>1048576</DiskUsage><ParentPID>9</ParentPID><ParentStartTime>z</ParentStartTime></Process>
              <Process Name="C:\Autre\agent.exe" PID="2"><StartTime>b</StartTime><CpuUsage>2000000</CpuUsage><DiskUsage>0</DiskUsage><ParentPID>1</ParentPID><ParentStartTime>a</ParentStartTime></Process>
              <Process Name="C:\Autre\pid-recycle.exe" PID="3"><StartTime>c</StartTime><CpuUsage>9000000</CpuUsage><DiskUsage>0</DiskUsage><ParentPID>1</ParentPID><ParentStartTime>ancien</ParentStartTime></Process>
              <Process PID="4"><StartTime>d</StartTime></Process>
              <Process Name="C:\Users\u\AppData\Local\Discord\app-1.2.3\Discord.exe" PID="5"><StartTime>e</StartTime><CpuUsage>4000000</CpuUsage><DiskUsage>0</DiskUsage></Process>
            </StartupData>
            """;
        BootImpact impact = BootImpact.Parse(new[] { boot, "<StartupData/>", "<tronqué" });
        Check("relevé illisible ignoré", impact.Boots == 2);
        BootCost? tray = impact.For(@"C:\Program Files\Tray\tray.exe");
        Check("coût avec les processus enfants, sans PID recyclé", tray is { CpuSeconds: 3, DiskMegabytes: 1, Boots: 1 });
        Check("dossier versionné reconnu", impact.For(@"C:\Users\u\AppData\Local\Discord\Update.exe")?.CpuSeconds == 4);
        Check("programme jamais vu", impact.For(@"C:\Program Files\Rien\rien.exe") == null);
    }

    private static void Junk(string folder)
    {
        string old = Write(Path.Combine(folder, "a", "vieux.tmp"), 1000, 90);
        string recent = Write(Path.Combine(folder, "b", "recent.tmp"), 1000, 0);
        string runtime = Write(Path.Combine(folder, ".net", "App", "native.dll"), 1000, 90);
        string locked = Write(Path.Combine(folder, "c", "ouvert.tmp"), 1000, 90);
        string outside = Write(Path.Combine(folder + "-dehors", "important.txt"), 1000, 90);
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c mklink /J \"{Path.Combine(folder, "jonction")}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
        Check("jonction de test créée", Directory.Exists(Path.Combine(folder, "jonction")));

        TimeSpan age = TimeSpan.FromDays(2);
        Check("mesure : anciens fichiers seulement", JunkFiles.Measure(new[] { folder }, age) is { Files: 2, Bytes: 2000 });
        HealthFixResult result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = JunkFiles.Delete("Test", new[] { folder }, age);
        Check("espace annoncé = espace libéré", result is { Success: true, FreedBytes: 1000 });
        Check("ancien fichier supprimé", !File.Exists(old));
        Check("fichier récent conservé", File.Exists(recent));
        Check("DLL .NET conservée", File.Exists(runtime));
        Check("fichier ouvert conservé et signalé", File.Exists(locked) && result.Message.Contains("1 fichier utilisé"));
        Check("jonction jamais suivie", File.Exists(outside));
        Directory.Delete(Path.Combine(folder, "jonction"));
        Check("dossier absent : aucun effet", JunkFiles.Measure(new[] { folder + "-rien" }, age).Files == 0);
    }

    private static void Journal(string path)
    {
        var journal = new UndoJournal(path);
        var first = new UndoEntry("UserRun", "App", "App", null, DateTime.Now);
        journal.Add(first);
        journal.Add(first with { Previous = "03" });
        Check("le premier état d'avant est conservé", journal.Read() is [{ Previous: null }]);
        journal.Add(first with { Kind = "Service", Previous = "auto" });
        Check("sources distinctes", new UndoJournal(path).Read().Count == 2);
        journal.Remove(first);
        Check("entrée retirée", journal.Read() is [{ Kind: "Service" }]);
        File.WriteAllText(path, "{ tronqué");
        Check("journal illisible mis de côté", journal.Read().Count == 0 && File.Exists(path + ".illisible"));
    }

    private static void Fixes(string path)
    {
        var journal = new UndoJournal(path);
        var undo = new UndoEntry("Service", "X", "X", "auto", DateTime.Now);
        HealthFinding Finding(string id, Func<HealthFixResult> apply)
            => new(id, HealthLevel.Advice, id, "") { Fix = new HealthFix(id, true, FixKind.Startup, apply) };
        List<HealthFixResult> results = HealthFixer.Apply(new[]
        {
            Finding("échec", () => throw new InvalidOperationException("refusé")),
            new HealthFinding("sans correction", HealthLevel.Info, "", ""),
            Finding("réussite", () => new HealthFixResult(true, "fait", 5, undo)),
        }, journal);
        Check("un échec est rapporté et n'arrête pas la suite", results is [{ Success: false }, { Success: true, FreedBytes: 5 }]);
        Check("changement noté pour annulation", journal.Read() is [{ Target: "X" }]);
        Equal("résumé des corrections", "1 action réussie, 1 échec, 0 Ko libérés", HealthFixer.Summarize(results));

        var order = new List<string>();
        HealthFinding Kind(string id, FixKind kind) => new(id, HealthLevel.Advice, id, "")
        { Fix = new HealthFix(id, true, kind, () => { order.Add(id); return new HealthFixResult(true, id); }) };
        var steps = new List<FixProgress>();
        HealthFinding[] selection = { Kind("fichiers", FixKind.Delete), Kind("démarrage", FixKind.Startup), Kind("restauration", FixKind.Protect) };
        HealthFixer.Apply(selection, journal, steps.Add);
        Check("point de restauration créé avant tout le reste", order is ["restauration", "fichiers", "démarrage"]);
        Check("avancement : un début et une fin par action", steps.Count == 6 && steps[0] is { Index: 1, Total: 3, Result: null }
            && steps[5] is { Index: 3, Total: 3, Result.Success: true });
        string question = HealthConfirmation.Describe(selection);
        Check("confirmation : le définitif est séparé du réversible",
            question.IndexOf("restauration", StringComparison.Ordinal) < question.IndexOf("démarrage", StringComparison.Ordinal)
            && question.IndexOf("Supprimer définitivement", StringComparison.Ordinal) < question.IndexOf("fichiers", StringComparison.Ordinal));

        byte[] disabled = StartupEntries.DisabledValue(DateTime.UtcNow);
        Check("valeur « désactivé » de Windows", disabled.Length == 12 && !StartupEntries.IsEnabledValue(disabled));
        Check("absence de valeur = activé", StartupEntries.IsEnabledValue(null) && StartupEntries.IsEnabledValue(new byte[] { 2, 0, 0 }));
    }

    private static void Findings()
    {
        StartupEntry Entry(string name, string path, bool enabled = true) => new(StartupSource.UserRun, name, name, path, path, enabled);
        string known = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        List<HealthFinding> programs = StartupChecks.Programs(new[]
        {
            Entry("Steam", known) with { Command = @"C:\Jeux\Steam\steam.exe" },
            Entry("Discord", known), Entry("Inconnu", known), Entry("SecurityHealth", known),
            Entry("Coupé", known, enabled: false), Entry("Disparu", @"C:\Program Files\Disparu\a.exe"),
        }, null, Array.Empty<RunningProgram>()).ToList();
        HealthFix? Fix(string text) => programs.Single(item => item.Title.StartsWith(text)).Fix;
        Check("seuls les programmes actifs et discutables", programs.Count == 4);
        Check("inutile au démarrage : présélectionné", Fix("Steam") is { Recommended: true, Kind: FixKind.Startup });
        Check("chaque programme dit ce que fera la correction", programs.All(item => item.HowTo.Length > 0 && item.Fix!.Target.Length > 0));
        Check("selon l'usage : jamais présélectionné", Fix("Discord") is { Recommended: false });
        Check("inconnu : jamais présélectionné", Fix("Inconnu") is { Recommended: false });
        Check("programme supprimé : présélectionné", Fix("Disparu") is { Recommended: true });

        var crash = new BlueScreen(new DateTime(2026, 12, 20), 0x133);
        HealthFinding bsod = StabilityChecks.BlueScreens(new[] { crash, crash }, Array.Empty<GraphicsFault>()).Single();
        Check("écrans bleus : critique et code nommé", bsod.Level == HealthLevel.Critical && bsod.Detail.Contains("DPC_WATCHDOG_VIOLATION"));
        Check("code lu dans l'événement", EventQueries.BugCheckCode("0x00000133 (0x0000000000000001, 0x1e00)") == 0x133);
        Check("Defender actif et à jour", WindowsChecks.DecodeProductState(397568) == (true, true));
        Check("Defender actif, signatures anciennes", WindowsChecks.DecodeProductState(397584) == (true, false));
        Check("Defender désactivé", WindowsChecks.DecodeProductState(393472) == (false, true));
        Check("mises à jour manquantes", UpdateCheck.Describe(new WindowsUpdateStatus(new[] { "KB1" }, 1, 0)).Single().Level == HealthLevel.Advice);
        Check("signatures seules : à jour", UpdateCheck.Describe(new WindowsUpdateStatus(Array.Empty<string>(), 1, 2)).Single().Level == HealthLevel.Ok);
        Equal("dossier d'installation AppData", @"C:\Users\u\AppData\Local\Discord\", RunningPrograms.InstallFolder(@"C:\Users\u\AppData\Local\Discord\Discord.exe"));
        Equal("dossier d'installation Program Files", @"C:\Program Files\LGHUB\", RunningPrograms.InstallFolder(@"C:\Program Files\LGHUB\system_tray\a.exe"));
        Equal("dossier d'installation ailleurs", @"D:\Jeux\Titre\", RunningPrograms.InstallFolder(@"D:\Jeux\Titre\bin\a.exe"));
    }

    private static void Areas()
    {
        HealthFinding Item(HealthArea area, HealthLevel level, string id = "x") => new(id, level, id, "") { Area = area };
        AreaSummary Tile(HealthReport report, HealthArea area) => HealthAreas.Summarize(report).Single(item => item.Area == area);

        var pending = new HealthReport { Findings = new[] { Item(HealthArea.Startup, HealthLevel.Optional), Item(HealthArea.Junk, HealthLevel.Advice) },
            Unavailable = new[] { new MissedCheck(HealthArea.Protection, "pare-feu") } };
        Check("six domaines, tous décrits", HealthAreas.All.Length == 6 && HealthAreas.All.All(area =>
            HealthAreas.Title(area).Length > 0 && HealthAreas.Scope(area).Length > 0));
        Check("Windows Update attendu : en cours", Tile(pending, HealthArea.Updates).State == AreaState.Running);
        Check("contrôle manquant : jamais « OK »", Tile(pending, HealthArea.Protection) is { State: AreaState.Unknown, Figure: "Contrôle incomplet" });
        Check("constat critique : prioritaire", Tile(new HealthReport { Findings = new[] { Item(HealthArea.Stability, HealthLevel.Critical) } }, HealthArea.Stability).State == AreaState.Urgent);
        Check("choix personnel : à voir, pas à corriger", Tile(pending, HealthArea.Startup).State == AreaState.Look);
        Check("conseil : à corriger", Tile(pending, HealthArea.Junk).State == AreaState.Fix);
        Check("aucun constat : OK", Tile(pending, HealthArea.Disk).State == AreaState.Ok);

        HealthReport updated = pending.With(new UpdateReading(new WindowsUpdateStatus(Array.Empty<string>(), 0, 0)));
        Check("réponse reçue : à jour", Tile(updated, HealthArea.Updates) is { State: AreaState.Ok, Figure: "À jour" });
        Check("les autres constats sont conservés", updated.Findings.Count == pending.Findings.Count + 1 && updated.Unavailable.Count == 1);
        HealthReport failed = updated.With(UpdateReading.Failed());
        Check("réponse en échec : non vérifié", Tile(failed, HealthArea.Updates).State == AreaState.Unknown && failed.Updates != UpdateReading.Pending);
        Check("réponse remplacée, jamais doublée", failed.Findings.All(item => item.Id != UpdateCheck.FindingId)
            && failed.With(UpdateReading.Failed()).Unavailable.Count == 2);

        HealthFinding manual = Item(HealthArea.Stability, HealthLevel.Critical, "manuel");
        HealthFinding automatic = Item(HealthArea.Junk, HealthLevel.Advice, "auto") with { Fix = new HealthFix("auto", true, FixKind.Delete, () => new HealthFixResult(true, "")) };
        string[] Titles(params HealthFinding[] items) => HealthGroups.Build(new HealthReport { Findings = items }, Array.Empty<UndoEntry>()).Select(group => group.Title).ToArray();
        Check("urgence manuelle en premier", Titles(automatic, manual) is [HealthGroups.Manual, HealthGroups.Automatic]);
        Check("sinon, ce que Tweakly corrige en premier", Titles(automatic, manual with { Level = HealthLevel.Advice }) is [HealthGroups.Automatic, HealthGroups.Manual]);
    }

    private sealed class Recorder : IProgress<ScanProgress>
    {
        public readonly List<ScanProgress> Steps = new();
        public void Report(ScanProgress value) => Steps.Add(value);
    }

    private static void Progress()
    {
        var recorder = new Recorder();
        var tracker = new ScanTracker(recorder);
        for (int i = 0; i < 4; i++) tracker.Add("contrôle " + i, i < 2 ? HealthArea.Junk : HealthArea.Disk);
        tracker.Report();
        Equal("avancement au départ", "0 vérification sur 4. En cours : contrôle 0, contrôle 1 et 2 autres", recorder.Steps[0].Describe());
        Parallel.For(0, 4, i => tracker.Finish("contrôle " + i, i < 2 ? HealthArea.Junk : HealthArea.Disk, Stopwatch.StartNew()));
        Check("avancement : jamais en arrière", recorder.Steps.Select(step => step.Done).SequenceEqual(new[] { 0, 1, 2, 3, 4 }));
        Check("avancement : domaines vérifiés à la fin", recorder.Steps[^1].PendingAreas.Count == 0 && recorder.Steps[0].PendingAreas.Count == 2);
        Equal("avancement terminé", "4 vérifications sur 4", recorder.Steps[^1].Describe());
        Check("durée de chaque contrôle", tracker.Durations.Count == 4);
    }

    private static void Stability()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0);
        List<GraphicsFault> faults = GraphicsFaults.Merge(new[] { now.AddDays(-2), now.AddDays(-2).AddMinutes(3), now.AddDays(-2).AddMinutes(20), now.AddDays(-45) }, now);
        Check("un blocage = une ligne, limité à 30 jours", faults.Count == 2 && faults[0].When == now.AddDays(-2));

        var fault = new GraphicsFault(new DateTime(2026, 12, 2, 18, 18, 0));
        var after = new BlueScreen(new DateTime(2026, 12, 3, 0, 13, 0), 0x133);
        var later = new BlueScreen(new DateTime(2026, 12, 20, 5, 2, 0), 0x133);
        HealthFinding linked = StabilityChecks.BlueScreens(new[] { later, after }, new[] { fault }).Single();
        Check("erreur graphique avant un écran bleu : piste, pas preuve", linked.Detail.Contains("À vérifier en premier") && linked.Detail.Contains("6 heures avant"));
        Check("étapes graphiques proposées", linked.HowTo == StabilityChecks.Steps("gpu"));
        HealthFinding alone = StabilityChecks.BlueScreens(new[] { later }, new[] { fault }).Single();
        Check("trop éloignée : aucun lien annoncé", !alone.Detail.Contains("À vérifier en premier") && alone.HowTo == StabilityChecks.Steps("driver"));
        Check("0x133 : un pilote, pas le processeur", HardwareNamer.BugCheckFamily(0x133) == "driver" && HardwareNamer.BugCheckFamily(0x101) == "cpu");
        Check("aucun blocage : rien à signaler", !StabilityChecks.Graphics(Array.Empty<GraphicsFault>(), false).Any());
        Check("étapes déjà données : pas répétées", StabilityChecks.Graphics(new[] { fault }, true).Single().HowTo.Split('\n').Length == 1
            && StabilityChecks.Graphics(new[] { fault }, false).Single().HowTo == StabilityChecks.Steps("gpu"));
    }

    private static void RealTimes()
    {
        Check("date d'un blocage graphique", WerDumpName.TryGetTime(@"C:\x\WATCHDOG-20261127-1519.dmp", out DateTime live, out bool exact)
            && exact && live == new DateTime(2026, 11, 27, 15, 19, 0));
        Check("date d'un écran bleu, sans heure", WerDumpName.TryGetTime(@"C:\Windows\Minidump\122026-13906-01.dmp", out DateTime mini, out bool hour)
            && !hour && mini == new DateTime(2026, 12, 20));
        foreach (string text in new[] { "", "rapport.dmp", "WATCHDOG-20261399-1519.dmp" })
            Check("nom sans date : " + text, !WerDumpName.TryGetTime(text, out _, out _));
    }

    // ── Bilan réel, en lecture seule ─────────────────────────────────────────
    internal static async Task<int> ScanAsync(string? output = null)
    {
        using StreamWriter? file = output == null ? null : new StreamWriter(output) { AutoFlush = true };
        if (file != null) Console.SetOut(file);
        // Ne change que le jeton de ce processus : vérifie le correctif du vidage du cache mémoire.
        try { MemoryCleaner.EnableProfilePrivilege(); Console.WriteLine("Privilège du cache mémoire : accordé"); }
        catch (Exception ex) { Console.WriteLine("Privilège du cache mémoire : " + ex.Message); }

        var watch = Stopwatch.StartNew();
        Task<UpdateReading> updates = HealthScanner.ReadUpdatesAsync();
        var recorder = new Recorder();
        HealthReport report = await HealthScanner.ScanAsync(recorder);
        Console.WriteLine($"Bilan local : {watch.Elapsed.TotalSeconds:F1} s, {recorder.Steps.Count} étapes affichées");
        report = report.With(await updates);
        Console.WriteLine($"Avec Windows Update : {watch.Elapsed.TotalSeconds:F1} s");
        Console.WriteLine("Contrôles les plus longs : " + string.Join(", ", report.Durations.Take(6).Select(item => $"{item.Name} {item.Seconds:F1} s")));
        foreach (AreaSummary area in HealthAreas.Summarize(report))
            Console.WriteLine($"  {HealthAreas.Title(area.Area)} : {HealthAreas.Label(area.State)}, {area.Figure}");
        foreach (HealthFinding item in report.Findings)
            Console.WriteLine($"[{item.Level}] {(item.Fix == null ? " " : item.Fix.Recommended ? "X" : "o")} {item.Title} | {item.Measure} | {item.Detail} | {item.HowTo.Replace("\n", " / ")} | {item.OpenTarget}");
        Console.WriteLine("Non vérifié : " + string.Join(", ", report.Unavailable.Select(check => check.Name)));
        return 0;
    }

    /// <summary>
    /// Aller-retour réel de l'interrupteur de démarrage sur une entrée fictive, qui ne lance rien et est retirée ensuite.
    /// </summary>
    internal static int StartupRoundtrip()
    {
        const string approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        string name = "Tweakly_Test_" + Guid.NewGuid().ToString("N");
        var entry = new StartupEntry(StartupSource.UserRun, name, name, "", "", true);
        bool Exists() { using RegistryKey? key = Registry.CurrentUser.OpenSubKey(approved); return key?.GetValue(name) != null; }
        UndoEntry undo = StartupEntries.Disable(entry);
        bool written = Exists();
        StartupEntries.Restore(undo);
        bool restored = !Exists();
        Console.WriteLine($"Interrupteur écrit : {written}, état d'avant rétabli : {restored}");
        return written && restored ? 0 : 1;
    }

    private static string Write(string path, int size, int ageDays)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        DateTime when = DateTime.UtcNow.AddDays(-ageDays);
        File.SetCreationTimeUtc(path, when);
        File.SetLastWriteTimeUtc(path, when);
        return path;
    }

    private static void Equal(string name, string expected, string actual, bool ignoreCase = false)
        => Check($"{name} (obtenu : {actual})", expected.Equals(actual, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private static void Check(string name, bool condition)
    {
        if (condition) _passed++;
        else Failures.Add(name);
    }
}
