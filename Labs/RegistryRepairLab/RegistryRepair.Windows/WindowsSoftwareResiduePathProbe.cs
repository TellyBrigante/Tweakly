using System.Runtime.InteropServices;
using RegistryRepair.Core;

namespace RegistryRepair.Windows;

public static partial class WindowsSoftwareResiduePathProbe
{
    public static SoftwareResidueProductResult ProbeProduct(RegistryAddress _, string productCode)
    {
        if (!Guid.TryParse(productCode, out Guid product))
            return new(SoftwareResidueProductState.Unknown, "Installer product code is invalid.");
        try
        {
            return ProductStateResult(MsiQueryProductState(product.ToString("B").ToUpperInvariant()));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
                                     BadImageFormatException)
        {
            return new(SoftwareResidueProductState.Unknown,
                "Installer verification unavailable: " + error.GetType().Name + ".");
        }
    }

    private static SoftwareResidueProductResult ProductStateResult(int state) => state switch
    {
        5 => new(SoftwareResidueProductState.Registered, "Windows Installer: installed for the current user."),
        1 => new(SoftwareResidueProductState.Registered, "Windows Installer: advertised product; registration retained."),
        // INSTALLSTATE_ABSENT is an installation for another user, not a residue.
        2 => new(SoftwareResidueProductState.Registered, "Windows Installer: installed for another user."),
        -1 => new(SoftwareResidueProductState.NotRegistered, "Windows Installer: product not registered in the queried context."),
        _ => new(SoftwareResidueProductState.Unknown, "Installer state could not be verified: " + state + "."),
    };

    [LibraryImport("msi.dll", EntryPoint = "MsiQueryProductStateW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MsiQueryProductState(string productCode);

    public static SoftwareResiduePathResult Probe(RegistryAddress _, string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            string kind = attributes.HasFlag(FileAttributes.Directory) ? "Directory" : "File";
            return new SoftwareResiduePathResult(SoftwareResiduePathState.Present, kind + " exists.");
        }
        catch (FileNotFoundException)
        {
            return Missing(path);
        }
        catch (DirectoryNotFoundException)
        {
            return Missing(path);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or
                                     System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return new SoftwareResiduePathResult(
                SoftwareResiduePathState.Unknown,
                "Path could not be verified: " + error.GetType().Name + ".");
        }
    }

    private static SoftwareResiduePathResult Missing(string path, Func<string, FileAttributes>? readParent = null)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        if (windows.Length == 0 || path.Equals(windows, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
            return new(SoftwareResiduePathState.Unknown, "System path retained: absence is not proof of a software residue.");
        readParent ??= File.GetAttributes;
        for (string? parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
        {
            try
            {
                FileAttributes attributes = readParent(parent);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
                    return new(SoftwareResiduePathState.Unknown, "Parent path is redirected or is not a directory; entry retained.");
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or
                                         System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return new(SoftwareResiduePathState.Unknown, "Parent path could not be verified: " + error.GetType().Name + ".");
            }
        }
        return new(SoftwareResiduePathState.Missing, "Path not found.");
    }
}
