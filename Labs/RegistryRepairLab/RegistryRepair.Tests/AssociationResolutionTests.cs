using RegistryRepair.Core;

namespace RegistryRepair.Tests;

internal static class AssociationResolutionTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return Test("association: registered effective default preserves legacy evidence", () =>
        {
            var fixture = new Fixture(new RegistryAssociationResolution(
                RegistryAssociationResolutionState.Configured,
                "Tweakly.Current.1"));
            fixture.SeedProgId("Tweakly.Current.1");

            RegistryInspectionFinding finding = fixture.Single();
            Equal("FILE_ASSOCIATION_LEGACY_REFERENCE", finding.Code);
            Equal(RegistryInspectionStatus.Informational, finding.Status);
            True(finding.Evidence.Any(item => item == "Legacy ProgID=Tweakly.Legacy.1"));
            True(finding.Evidence.Any(item => item == "Effective ProgID=Tweakly.Current.1"));
        });
        yield return Test("association: missing effective ProgID is unusual", () =>
        {
            var fixture = new Fixture(new RegistryAssociationResolution(
                RegistryAssociationResolutionState.Configured,
                "Tweakly.Missing.2"));

            RegistryInspectionFinding finding = fixture.Single();
            Equal("FILE_ASSOCIATION_EFFECTIVE_PROGID_MISSING", finding.Code);
            Equal(RegistryInspectionStatus.Review, finding.Status);
        });
        yield return Test("association: absent effective default remains visible", () =>
        {
            var fixture = new Fixture(new RegistryAssociationResolution(
                RegistryAssociationResolutionState.NotConfigured));

            Equal("FILE_ASSOCIATION_NO_EFFECTIVE_DEFAULT", fixture.Single().Code);
        });
        yield return Test("association: resolver failure is not reported as absence", () =>
        {
            var fixture = new Fixture(new RegistryAssociationResolution(
                RegistryAssociationResolutionState.Unavailable,
                Error: "test failure"));

            RegistryInspectionFinding finding = fixture.Single();
            Equal("FILE_ASSOCIATION_EFFECTIVE_UNAVAILABLE", finding.Code);
            Equal(RegistryInspectionStatus.Unreadable, finding.Status);
            True(finding.Evidence.Contains("test failure"));
        });
        yield return Test("association: resolver exception stays isolated", () =>
        {
            var fixture = new Fixture(_ => throw new InvalidOperationException("test"));
            Equal("FILE_ASSOCIATION_EFFECTIVE_UNAVAILABLE", fixture.Single().Code);
        });
    }

    private static (string Name, Func<Task> Run) Test(string name, Action run) =>
        (name, () =>
        {
            run();
            return Task.CompletedTask;
        });

    private static void True(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected true.");
    }

    private static void Equal<T>(T expected, T actual) where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    private sealed class Fixture
    {
        private const string Extension = ".tweakly-association-test";
        private readonly InMemoryRegistryBackend _backend = new();
        private readonly RegistryContextInspector _inspector;

        public Fixture(RegistryAssociationResolution resolution)
            : this(_ => resolution)
        {
        }

        public Fixture(Func<string, RegistryAssociationResolution> resolver)
        {
            var address = new RegistryAddress(
                RegistryHiveId.LocalMachine,
                RegistryViewId.Registry64,
                $@"SOFTWARE\Classes\{Extension}",
                string.Empty);
            _backend.Seed(address, new RegistrySnapshot(
                KeyExists: true,
                ValueExists: true,
                RawRegistryValue.String("Tweakly.Legacy.1"),
                SecurityDescriptorSddl: "D:AI"));
            _inspector = new RegistryContextInspector(_backend, extension =>
            {
                Equal(Extension, extension);
                return resolver(extension);
            });
        }

        public void SeedProgId(string progId)
        {
            var address = new RegistryAddress(
                RegistryHiveId.LocalMachine,
                RegistryViewId.Registry64,
                $@"SOFTWARE\Classes\{progId}",
                string.Empty);
            _backend.Seed(address, new RegistrySnapshot(
                KeyExists: true,
                ValueExists: true,
                RawRegistryValue.String("Tweakly test application"),
                SecurityDescriptorSddl: "D:AI"));
        }

        public RegistryInspectionFinding Single() =>
            _inspector.Inspect(new WindowsIdentity(26100, "Professional", true))
                .Single(finding => finding.Category == RegistryInspectionCategory.FileAssociation);
    }
}
