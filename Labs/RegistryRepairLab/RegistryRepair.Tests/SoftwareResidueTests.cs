using RegistryRepair.Core;

namespace RegistryRepair.Tests;

internal static class SoftwareResidueTests
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Example";
    private const string AppPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Example.exe";
    private const string Folder = @"C:\Example App";
    private const string Executable = @"C:\Example App\uninstall.exe";
    private const string GuidUninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{F27CA13A-5322-4AA2-8400-C13B8B40054A}";

    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return Test("residue: empty registry", () => Equal(0, new Fixture().Inspect().Count));
        yield return Test("residue: missing folder and uninstaller are only candidates", () =>
        {
            var fixture = UninstallFixture();
            SoftwareResidueFinding result = fixture.Single();
            Equal(SoftwareResidueState.PotentialResidue, result.State);
            Equal(false, result.AutomaticCorrectionAvailable);
            Equal(true, result.Evidence.Any(line => line.Contains(Folder, StringComparison.Ordinal)));
            Equal(true, result.Evidence.Any(line => line.Contains(Executable, StringComparison.Ordinal)));
        });
        foreach (string path in new[] { Folder, Executable })
            yield return Test("residue: existing target " + path, () =>
            {
                var fixture = UninstallFixture();
                fixture.Paths[path] = SoftwareResiduePathState.Present;
                Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
            });
        yield return Test("residue: live uninstaller without installation folder metadata", () =>
        {
            var fixture = new Fixture();
            fixture.Seed(Uninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
            fixture.Paths[Executable] = SoftwareResiduePathState.Present;
            Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
        });
        yield return Test("residue: live folder without uninstall command metadata", () =>
        {
            var fixture = new Fixture();
            fixture.Seed(Uninstall, "InstallLocation", RawRegistryValue.String(Folder));
            fixture.Paths[Folder] = SoftwareResiduePathState.Present;
            Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
        });
        yield return Test("residue: live icon without installation folder metadata", () =>
        {
            var fixture = new Fixture();
            fixture.Seed(Uninstall, "DisplayIcon", RawRegistryValue.String("\"" + Executable + "\",0"));
            fixture.Paths[Executable] = SoftwareResiduePathState.Present;
            Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
        });
        yield return Test("residue: disconnected drive", () =>
        {
            var fixture = UninstallFixture();
            fixture.Paths[@"C:\"] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
            Equal(true, fixture.Probed.All(path => path == @"C:\"));
        });
        foreach (Exception error in new Exception[]
                 { new UnauthorizedAccessException("denied"), new IOException("disk error"),
                   new FileNotFoundException("unclassified absence"), new System.Security.SecurityException("security") })
            yield return Test("residue: probe exception " + error.GetType().Name, () =>
            {
                var fixture = UninstallFixture();
                fixture.ProbeError = error;
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
                Equal(true, fixture.Single().Evidence.Any(line => line.Contains(error.Message, StringComparison.Ordinal)));
            });
        yield return Test("residue: unknown target", () =>
        {
            var fixture = UninstallFixture();
            fixture.Paths.Remove(Executable);
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        foreach (string value in new[] { "WindowsInstaller", "SystemComponent", "ParentKeyName", "ReleaseType" })
            yield return Test("residue: managed entry " + value, () =>
            {
                var fixture = UninstallFixture();
                fixture.Seed(Uninstall, value, RawRegistryValue.DWord(1));
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
                Equal(0, fixture.Probed.Count);
            });
        yield return Test("residue: GUID product requires installer evidence", () =>
        {
            var fixture = new Fixture();
            fixture.Seed(Uninstall.Replace("Example", "{F27CA13A-5322-4AA2-8400-C13B8B40054A}", StringComparison.Ordinal),
                "DisplayName", RawRegistryValue.String("Example"));
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        yield return Test("residue: registered installer product is not a residue", () =>
        {
            var fixture = new Fixture { Product = new(SoftwareResidueProductState.Registered, "Registered product.") };
            fixture.Seed(GuidUninstall, "WindowsInstaller", RawRegistryValue.DWord(1));
            Equal(SoftwareResidueState.InstallerRegistrationPresent, fixture.Single().State);
            Equal(0, fixture.Probed.Count);
            Equal(1, fixture.ProductContexts.Count);
            Equal(false, fixture.Single().AutomaticCorrectionAvailable);
        });
        foreach (SoftwareResidueProductState state in new[]
                     { SoftwareResidueProductState.NotRegistered, SoftwareResidueProductState.Unknown })
            yield return Test("residue: MSI ownership retained when query returns " + state, () =>
            {
                var fixture = new Fixture { Product = new(state, "Simulated installer result.") };
                fixture.Seed(GuidUninstall, "WindowsInstaller", RawRegistryValue.DWord(1));
                fixture.Seed(GuidUninstall, "InstallLocation", RawRegistryValue.String(Folder));
                fixture.Seed(GuidUninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
                fixture.Paths[Folder] = fixture.Paths[Executable] = SoftwareResiduePathState.Missing;
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
                Equal(0, fixture.Probed.Count);
            });
        yield return Test("residue: GUID non-MSI entry with independently absent references", () =>
        {
            var fixture = new Fixture { Product = new(SoftwareResidueProductState.NotRegistered, "No registration.") };
            fixture.Seed(GuidUninstall, "InstallLocation", RawRegistryValue.String(Folder));
            fixture.Seed(GuidUninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
            fixture.Paths[Folder] = fixture.Paths[Executable] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.PotentialResidue, fixture.Single().State);
            fixture.Product = new(SoftwareResidueProductState.Registered, "Installed since the scan.");
            Equal(SoftwareResidueState.InstallerRegistrationPresent, fixture.Single().State);
            Equal(0, fixture.Backend.MaximumConcurrentWrites);
        });
        yield return Test("residue: GUID entry retained when installer verification is unavailable", () =>
        {
            var fixture = new Fixture { ProductError = new UnauthorizedAccessException("denied") };
            fixture.Seed(GuidUninstall, "InstallLocation", RawRegistryValue.String(Folder));
            fixture.Seed(GuidUninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
            fixture.Paths[Folder] = fixture.Paths[Executable] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        yield return Test("residue: incomplete metadata with only missing references is retained", () =>
        {
            var fixture = new Fixture();
            fixture.Seed(Uninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
            fixture.Paths[Executable] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        yield return Test("residue: shared external uninstaller", () =>
        {
            var fixture = UninstallFixture();
            fixture.Seed(Uninstall, "UninstallString", RawRegistryValue.String(@"C:\Shared\remove.exe /S"));
            fixture.Paths[@"C:\Shared\remove.exe"] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        foreach (string command in new[] { @"C:\Example App\uninstall.exe /S", "msiexec /x {product}",
                     @"%ProgramFiles%\Example\uninstall.exe", @"relative\uninstall.exe", "\"C:\\Example App\\uninstall.exe\"/S" })
            yield return Test("residue: ambiguous command " + command, () =>
            {
                var fixture = UninstallFixture();
                fixture.Seed(Uninstall, "UninstallString", RawRegistryValue.String(command));
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
                Equal(true, fixture.Probed.All(path => path == @"C:\" || path == Folder));
            });
        foreach (string value in new[] { "InstallLocation", "UninstallString" })
            yield return Test("residue: absent metadata " + value, () =>
            {
                var fixture = new Fixture();
                fixture.Seed(Uninstall, value, RawRegistryValue.String(value == "InstallLocation" ? Folder : Executable));
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
            });
        foreach (string value in new[] { "DisplayIcon", "QuietUninstallString" })
            yield return Test("residue: additional live reference " + value, () =>
            {
                var fixture = UninstallFixture();
                string target = @"C:\Other App\helper.exe";
                fixture.Seed(Uninstall, value, RawRegistryValue.String("\"" + target + "\"" +
                    (value == "DisplayIcon" ? ",-2" : " /S")));
                fixture.Paths[target] = SoftwareResiduePathState.Present;
                Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
            });
        yield return Test("residue: inaccessible icon prevents candidate", () =>
        {
            var fixture = UninstallFixture();
            fixture.Seed(Uninstall, "DisplayIcon", RawRegistryValue.String(@"C:\Other\icon.dll,0"));
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        yield return Test("residue: existing App Paths target", () =>
        {
            var fixture = AppPathFixture(@"C:\Example App\Example.exe");
            fixture.Paths[@"C:\Example App\Example.exe"] = SoftwareResiduePathState.Present;
            Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
        });
        yield return Test("residue: missing App Paths target is a candidate", () =>
        {
            var fixture = AppPathFixture(@"C:\Example App\Example.exe");
            fixture.Paths[@"C:\Example App\Example.exe"] = SoftwareResiduePathState.Missing;
            Equal(SoftwareResidueState.PotentialResidue, fixture.Single().State);
            Equal(false, fixture.Single().AutomaticCorrectionAvailable);
        });
        yield return Test("residue: App Paths implied exe extension", () =>
        {
            var fixture = AppPathFixture(@"C:\Example App\Example");
            fixture.Paths[@"C:\Example App\Example.exe"] = SoftwareResiduePathState.Present;
            Equal(SoftwareResidueState.ReferencedPathPresent, fixture.Single().State);
        });
        yield return Test("residue: DropTarget ownership unresolved", () =>
        {
            var fixture = AppPathFixture(@"C:\Example\Example.exe");
            fixture.Paths[@"C:\Example\Example.exe"] = SoftwareResiduePathState.Missing;
            fixture.Seed(AppPath, "DropTarget", RawRegistryValue.String("{COM}"));
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        foreach (string path in new[] { @"\\server\share\app.exe", @"\\?\C:\app.exe", @"C:app.exe",
                     @"%APPDATA%\app.exe", @"C:\A\..\app.exe", @"C:\A\app.exe:stream", @"C:\A\*.exe",
                     @"C:\A\app.exe ", @"C:\A.\app.exe", "\"C:\\A\\app.exe\" /arg", @"C:\" })
            yield return Test("residue: unresolved path " + path, () =>
            {
                var fixture = AppPathFixture(path);
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
            });
        foreach (RawRegistryValue raw in new[] { RawRegistryValue.DWord(1),
                     new RawRegistryValue(RegistryValueType.String, [0x41]),
                     new RawRegistryValue(RegistryValueType.String, [0x41, 0x00]),
                     new RawRegistryValue(RegistryValueType.String, [0x00, 0xD8, 0x00, 0x00]),
                     RawRegistryValue.String("C:\\A\0\\app.exe") })
            yield return Test("residue: invalid registry string " + Convert.ToHexString(raw.Data), () =>
            {
                var fixture = new Fixture();
                fixture.Seed(AppPath, string.Empty, raw);
                Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
                Equal(0, fixture.Probed.Count);
            });
        yield return Test("residue: registry access denied is not an empty success", () =>
        {
            var fixture = new Fixture();
            fixture.Backend.DenyReads = true;
            var results = fixture.Inspect();
            Equal(8, results.Count);
            Equal(true, results.All(result => result.State == SoftwareResidueState.Unverifiable));
            Equal(0, fixture.Probed.Count);
        });
        yield return Test("residue: individual key access denied", () =>
        {
            var fixture = UninstallFixture();
            fixture.Backend.DeniedInspectionAddresses.Add(Fixture.Address(Uninstall, string.Empty));
            Equal(SoftwareResidueState.Unverifiable, fixture.Single().State);
        });
        yield return Test("residue: HKCU HKLM and registry views remain distinct", () =>
        {
            var fixture = new Fixture();
            foreach (RegistryHiveId hive in new[] { RegistryHiveId.CurrentUser, RegistryHiveId.LocalMachine })
            foreach (RegistryViewId view in new[] { RegistryViewId.Registry32, RegistryViewId.Registry64 })
                fixture.Backend.Seed(Fixture.Address(AppPath, string.Empty) with { Hive = hive, View = view },
                    new RegistrySnapshot(true, true, RawRegistryValue.String(@"C:\Example\app.exe"), "D:AI"));
            fixture.Paths[@"C:\Example\app.exe"] = SoftwareResiduePathState.Missing;
            Equal(4, fixture.Inspect().Count);
            Equal(4, fixture.ProbeContexts.Select(a => (a.Hive, a.View)).Distinct().Count());
            var results32 = fixture.Inspect(false);
            Equal(2, results32.Count);
            Equal(true, results32.All(result => result.Address.View == RegistryViewId.Registry32));
        });
        yield return Test("residue: inspection preserves all values and ACL", () =>
        {
            var fixture = UninstallFixture();
            fixture.Seed(Uninstall, "Unrelated", RawRegistryValue.String("keep"));
            RegistryAddress address = Fixture.Address(Uninstall, string.Empty);
            RegistryKeySnapshot before = fixture.Backend.ReadKey(address).Snapshot!;
            fixture.Inspect();
            Equal(true, before.ContentEquals(fixture.Backend.ReadKey(address).Snapshot));
            Equal(0, fixture.Backend.MaximumConcurrentWrites);
        });
        yield return Test("residue: cancellation does not inspect targets", () =>
        {
            var fixture = UninstallFixture();
            try { fixture.Inspector().Inspect(new WindowsIdentity(26100, "Professional", true), new CancellationToken(true)); }
            catch (OperationCanceledException) { Equal(0, fixture.Probed.Count); return; }
            throw new InvalidOperationException("Expected cancellation.");
        });
    }

    private static Fixture UninstallFixture()
    {
        var fixture = new Fixture();
        fixture.Seed(Uninstall, "InstallLocation", RawRegistryValue.String(Folder));
        fixture.Seed(Uninstall, "UninstallString", RawRegistryValue.String("\"" + Executable + "\" /S"));
        fixture.Paths[Folder] = SoftwareResiduePathState.Missing;
        fixture.Paths[Executable] = SoftwareResiduePathState.Missing;
        return fixture;
    }

    private static Fixture AppPathFixture(string target)
    {
        var fixture = new Fixture();
        fixture.Seed(AppPath, string.Empty, RawRegistryValue.String(target));
        return fixture;
    }

    private static (string Name, Func<Task> Run) Test(string name, Action test) =>
        (name, () => { test(); return Task.CompletedTask; });

    private static void Equal<T>(T expected, T actual) where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; actual {actual}.");
    }

    private sealed class Fixture
    {
        public InMemoryRegistryBackend Backend { get; } = new();
        public Dictionary<string, SoftwareResiduePathState> Paths { get; } = new(StringComparer.OrdinalIgnoreCase)
            { [@"C:\"] = SoftwareResiduePathState.Present };
        public List<string> Probed { get; } = [];
        public List<RegistryAddress> ProbeContexts { get; } = [];
        public Exception? ProbeError { get; set; }
        public SoftwareResidueProductResult? Product { get; set; }
        public Exception? ProductError { get; set; }
        public List<RegistryAddress> ProductContexts { get; } = [];

        public static RegistryAddress Address(string path, string name) =>
            new(RegistryHiveId.CurrentUser, RegistryViewId.Registry64, path, name);

        public void Seed(string path, string name, RawRegistryValue value) =>
            Backend.Seed(Address(path, name), new RegistrySnapshot(true, true, value, "D:AI"));

        public RegistrySoftwareResidueInspector Inspector() => new(Backend, (address, path) =>
        {
            Probed.Add(path);
            ProbeContexts.Add(address);
            if (ProbeError is not null) throw ProbeError;
            return new(Paths.GetValueOrDefault(path, SoftwareResiduePathState.Unknown), "Simulated evidence.");
        }, Product is null && ProductError is null ? null : (address, product) =>
        {
            ProductContexts.Add(address);
            if (ProductError is not null) throw ProductError;
            return Product ?? new(SoftwareResidueProductState.Unknown, "Simulated unavailable verification.");
        });

        public IReadOnlyList<SoftwareResidueFinding> Inspect(bool is64Bit = true) =>
            Inspector().Inspect(new WindowsIdentity(26100, "Professional", is64Bit));

        public SoftwareResidueFinding Single() => Inspect().Single();
    }
}
