using System.Text;

namespace RegistryRepair.Core;

public enum SoftwareResidueState
{
    Unverifiable,
    ReferencedPathPresent,
    PotentialResidue,
    InstallerRegistrationPresent,
}

public enum SoftwareResiduePathState
{
    Unknown,
    Present,
    Missing,
}

public sealed record SoftwareResiduePathResult(SoftwareResiduePathState State, string Detail);

public enum SoftwareResidueProductState
{
    Unknown,
    NotRegistered,
    Registered,
}

public sealed record SoftwareResidueProductResult(SoftwareResidueProductState State, string Detail);

public sealed record SoftwareResidueFinding(
    RegistryAddress Address,
    SoftwareResidueState State,
    IReadOnlyList<string> Evidence,
    Uri Source)
{
    public bool AutomaticCorrectionAvailable => false;
}

public sealed class RegistrySoftwareResidueInspector
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string AppPathsPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private static readonly Uri UninstallSource = new(
        "https://learn.microsoft.com/windows/win32/msi/uninstall-registry-key");
    private static readonly Uri AppPathsSource = new(
        "https://learn.microsoft.com/windows/win32/shell/app-registration");
    private static readonly Encoding StrictUnicode = new UnicodeEncoding(false, false, true);
    private readonly IRegistryInspectionBackend _backend;
    private readonly Func<RegistryAddress, string, SoftwareResiduePathResult> _readPath;
    private readonly Func<RegistryAddress, string, SoftwareResidueProductResult>? _readProduct;

    // The probe must preserve the registry user's context and view, and distinguish
    // confirmed absence from denied access, disconnected drives and unresolved links.
    public RegistrySoftwareResidueInspector(
        IRegistryInspectionBackend backend,
        Func<RegistryAddress, string, SoftwareResiduePathResult> readPath,
        Func<RegistryAddress, string, SoftwareResidueProductResult>? readProduct = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _readPath = readPath ?? throw new ArgumentNullException(nameof(readPath));
        _readProduct = readProduct;
    }

    public IReadOnlyList<SoftwareResidueFinding> Inspect(
        WindowsIdentity windows,
        CancellationToken cancellationToken = default)
    {
        var findings = new List<SoftwareResidueFinding>();
        RegistryViewId[] views = windows.Is64BitOperatingSystem
            ? [RegistryViewId.Registry64, RegistryViewId.Registry32]
            : [RegistryViewId.Registry32];
        foreach (RegistryHiveId hive in new[] { RegistryHiveId.CurrentUser, RegistryHiveId.LocalMachine })
        foreach (RegistryViewId view in views)
        foreach (string path in new[] { UninstallPath, AppPathsPath })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = new RegistryAddress(hive, view, path, string.Empty);
            Uri source = path == UninstallPath ? UninstallSource : AppPathsSource;
            RegistrySubKeyReadResult children = _backend.EnumerateSubKeyNames(root);
            if (!children.Success)
            {
                findings.Add(new(root, SoftwareResidueState.Unverifiable,
                    [children.ErrorCode ?? "READ_FAILED", children.ErrorMessage ?? "Enumeration unavailable."], source));
                continue;
            }
            if (!children.KeyExists)
                continue;

            foreach (string name in children.SubKeyNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RegistryAddress address = root with { KeyPath = path + "\\" + name };
                RegistryKeyReadResult read = _backend.ReadKey(address);
                if (!read.Success || read.Snapshot?.KeyExists != true)
                {
                    findings.Add(new(address, SoftwareResidueState.Unverifiable,
                        [read.ErrorCode ?? "ENTRY_UNAVAILABLE", read.ErrorMessage ?? "Entry no longer readable."], source));
                    continue;
                }

                var evidence = new List<string>();
                if (TryText(read.Snapshot.Values, "DisplayName", out string displayName) && displayName.Length > 0)
                    evidence.Add("Application=" + displayName);
                SoftwareResidueState state = path == UninstallPath
                    ? InspectUninstall(address, name, read.Snapshot.Values, evidence)
                    : InspectAppPath(address, read.Snapshot.Values, evidence);
                findings.Add(new(address, state, evidence, source));
            }
        }
        return findings;
    }

    private SoftwareResidueState InspectAppPath(
        RegistryAddress address, IReadOnlyDictionary<string, RawRegistryValue> values, List<string> evidence)
    {
        if (!TryText(values, string.Empty, out string target) || !TryLocalPath(target, out target))
            return Unknown(evidence, "App Paths target is missing, malformed or not an explicit local path.");

        string leaf = target[(target.LastIndexOf('\\') + 1)..];
        if (!leaf.Contains('.'))
            target += ".exe"; // ShellExecute adds this extension for App Paths.
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Unknown(evidence, "App Paths target type is outside this detector's scope.");

        SoftwareResiduePathState state = CheckPath(address, target, evidence);
        if (state == SoftwareResiduePathState.Present)
            return SoftwareResidueState.ReferencedPathPresent;
        if (state != SoftwareResiduePathState.Missing)
            return SoftwareResidueState.Unverifiable;
        if (values.ContainsKey("DropTarget"))
            return Unknown(evidence, "A DropTarget registration requires a separate COM ownership check.");

        evidence.Add("Missing executable: potential residue, not proof of uninstallation or permission to delete the key.");
        return SoftwareResidueState.PotentialResidue;
    }

    private SoftwareResidueState InspectUninstall(
        RegistryAddress address, string name, IReadOnlyDictionary<string, RawRegistryValue> values,
        List<string> evidence)
    {
        bool hasProductCode = Guid.TryParse(name, out Guid productCode);
        SoftwareResidueProductState productState = SoftwareResidueProductState.Unknown;
        if (hasProductCode && _readProduct is not null)
        {
            try
            {
                SoftwareResidueProductResult product = _readProduct(address, productCode.ToString("B"));
                evidence.Add(product.Detail);
                productState = product.State;
                if (productState == SoftwareResidueProductState.Registered)
                    return SoftwareResidueState.InstallerRegistrationPresent;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                         System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                evidence.Add("Installer verification failed: " + error.GetType().Name + ".");
            }
        }

        if (HasNonzeroOrInvalidFlag(values, "WindowsInstaller") ||
            HasNonzeroOrInvalidFlag(values, "SystemComponent") ||
            values.ContainsKey("ParentKeyName") || values.ContainsKey("ReleaseType"))
            return Unknown(evidence, "Installer-managed or system entry: product ownership must be verified separately.");

        bool validLocation = TryText(values, "InstallLocation", out string location) && TryLocalPath(location, out location);
        string executable = string.Empty;
        bool validCommand = TryText(values, "UninstallString", out string command) && TryExecutable(command, out executable);

        SoftwareResiduePathState folderState = validLocation
            ? CheckPath(address with { ValueName = "InstallLocation" }, location, evidence)
            : SoftwareResiduePathState.Unknown;
        SoftwareResiduePathState executableState = validCommand
            ? CheckPath(address with { ValueName = "UninstallString" }, executable, evidence)
            : SoftwareResiduePathState.Unknown;
        if (folderState == SoftwareResiduePathState.Present || executableState == SoftwareResiduePathState.Present)
            return SoftwareResidueState.ReferencedPathPresent;

        bool extraUnverifiable = false;
        foreach (string valueName in new[] { "QuietUninstallString", "DisplayIcon" })
        {
            if (!values.ContainsKey(valueName))
                continue;
            if (!TryText(values, valueName, out string text))
            {
                evidence.Add(valueName + " is malformed.");
                extraUnverifiable = true;
                continue;
            }
            if (text.Length == 0)
                continue;
            string extraPath;
            bool valid = valueName == "DisplayIcon"
                ? TryIconPath(text, out extraPath)
                : TryExecutable(text, out extraPath);
            if (!valid)
            {
                evidence.Add(valueName + " cannot be resolved unambiguously.");
                extraUnverifiable = true;
                continue;
            }
            SoftwareResiduePathState extraState = CheckPath(address with { ValueName = valueName }, extraPath, evidence);
            if (extraState == SoftwareResiduePathState.Present)
                return SoftwareResidueState.ReferencedPathPresent;
            if (extraState != SoftwareResiduePathState.Missing)
                extraUnverifiable = true;
        }

        if (!validLocation || !validCommand)
            return Unknown(evidence, "Installation location or uninstall command is missing, malformed or ambiguous.");
        if (folderState != SoftwareResiduePathState.Missing || executableState != SoftwareResiduePathState.Missing ||
            extraUnverifiable)
            return SoftwareResidueState.Unverifiable;
        if (!executable.StartsWith(location.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            return Unknown(evidence, "The uninstaller is outside the declared installation folder; ownership is unresolved.");
        if (hasProductCode && productState != SoftwareResidueProductState.NotRegistered)
            return Unknown(evidence, "Installer registration could not be ruled out; the entry is retained.");

        evidence.Add("Declared folder and related executable are missing; uninstallation itself is not proven.");
        return SoftwareResidueState.PotentialResidue;
    }

    private SoftwareResiduePathState CheckPath(RegistryAddress address, string path, List<string> evidence)
    {
        try
        {
            SoftwareResiduePathResult drive = _readPath(address, path[..3]);
            if (drive.State != SoftwareResiduePathState.Present)
            {
                evidence.Add(path[..3] + ": drive not verified. " + drive.Detail);
                return SoftwareResiduePathState.Unknown;
            }
            SoftwareResiduePathResult result = _readPath(address, path);
            evidence.Add(path + ": " + result.State + ". " + result.Detail);
            return result.State;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                     System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            evidence.Add(path + ": verification failed. " + error.Message);
            return SoftwareResiduePathState.Unknown;
        }
    }

    private static bool HasNonzeroOrInvalidFlag(IReadOnlyDictionary<string, RawRegistryValue> values, string name) =>
        values.TryGetValue(name, out RawRegistryValue? value) && !value.ContentEquals(RawRegistryValue.DWord(0));

    private static SoftwareResidueState Unknown(List<string> evidence, string reason)
    {
        evidence.Add(reason);
        return SoftwareResidueState.Unverifiable;
    }

    private static bool TryText(IReadOnlyDictionary<string, RawRegistryValue> values, string name, out string text)
    {
        text = string.Empty;
        if (!values.TryGetValue(name, out RawRegistryValue? value) ||
            value.Type is not RegistryValueType.String and not RegistryValueType.ExpandString ||
            value.Data.Length < 2 || value.Data.Length % 2 != 0 || value.Data[^1] != 0 || value.Data[^2] != 0)
            return false;
        try { text = StrictUnicode.GetString(value.Data).TrimEnd('\0'); }
        catch (DecoderFallbackException) { return false; }
        return !text.Contains('\0');
    }

    private static bool TryExecutable(string command, out string executable)
    {
        executable = string.Empty;
        string text = command.Trim();
        if (text.Length == 0)
            return false;
        string candidate;
        if (text[0] == '"')
        {
            int close = text.IndexOf('"', 1);
            if (close < 0 || (close + 1 < text.Length && !char.IsWhiteSpace(text[close + 1])))
                return false;
            candidate = text[1..close];
        }
        else
        {
            int space = 0;
            while (space < text.Length && !char.IsWhiteSpace(text[space])) space++;
            candidate = text[..space];
        }
        return candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               TryLocalPath(candidate, out executable);
    }

    private static bool TryIconPath(string text, out string path)
    {
        int comma = text.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(text[(comma + 1)..], out _))
            text = text[..comma];
        return TryLocalPath(text, out path);
    }

    private static bool TryLocalPath(string text, out string path)
    {
        path = text.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = path[1..^1];
        // Do not expand variables using the analyst's environment or guess relative,
        // network, device, wildcard or ambiguous Windows paths.
        if (path.Length <= 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return false;
        path = path.TrimEnd('\\');
        if (path.Length <= 3 || path[3..].Any(character =>
                char.IsControl(character) || "<>:\"/|?*%".Contains(character)))
            return false;
        return path[3..].Split('\\').All(part => part.Length > 0 &&
            part is not "." and not ".." && !part.EndsWith(' ') && !part.EndsWith('.'));
    }
}
