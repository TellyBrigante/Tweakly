using System.Runtime.InteropServices;
using RegistryRepair.Core;

namespace RegistryRepair.Windows;

public static class WindowsAssociationResolver
{
    private const int ErrorNoAssociation = unchecked((int)0x80070483);

    public static RegistryAssociationResolution QueryCurrentDefault(string extension)
    {
        object? registrationObject = null;
        IntPtr associationPointer = IntPtr.Zero;
        try
        {
            registrationObject = new ApplicationAssociationRegistration();
            var registration = (IApplicationAssociationRegistration)registrationObject;
            int result = registration.QueryCurrentDefault(extension, 0, 1, out associationPointer);
            if (result == ErrorNoAssociation)
                return new RegistryAssociationResolution(RegistryAssociationResolutionState.NotConfigured);
            if (result < 0)
                return Unavailable(result);

            string? progId = Marshal.PtrToStringUni(associationPointer);
            return string.IsNullOrWhiteSpace(progId)
                ? new RegistryAssociationResolution(
                    RegistryAssociationResolutionState.Unavailable,
                    Error: "Windows returned an empty effective association.")
                : new RegistryAssociationResolution(
                    RegistryAssociationResolutionState.Configured,
                    progId.Trim());
        }
        catch (COMException error)
        {
            return error.HResult == ErrorNoAssociation
                ? new RegistryAssociationResolution(RegistryAssociationResolutionState.NotConfigured)
                : Unavailable(error.HResult);
        }
        catch (Exception error) when (error is InvalidCastException or TypeLoadException)
        {
            return new RegistryAssociationResolution(
                RegistryAssociationResolutionState.Unavailable,
                Error: error.GetType().Name);
        }
        finally
        {
            if (associationPointer != IntPtr.Zero)
                Marshal.FreeCoTaskMem(associationPointer);
            if (registrationObject is not null && Marshal.IsComObject(registrationObject))
                Marshal.FinalReleaseComObject(registrationObject);
        }
    }

    private static RegistryAssociationResolution Unavailable(int hresult) => new(
        RegistryAssociationResolutionState.Unavailable,
        Error: $"HRESULT 0x{hresult:X8}");

    [ComImport]
    [Guid("4E530B0A-E611-4C77-A3AC-9031D022281B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationAssociationRegistration
    {
        [PreserveSig]
        int QueryCurrentDefault(
            [MarshalAs(UnmanagedType.LPWStr)] string query,
            int queryType,
            int queryLevel,
            out IntPtr association);
    }

    [ComImport]
    [Guid("591209C7-767B-42B2-9FBA-44EE4615F2C7")]
    private sealed class ApplicationAssociationRegistration;
}
