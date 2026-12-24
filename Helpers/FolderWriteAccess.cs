using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Optimisation_Tool.Helpers
{
    /// <summary>Indique si un programme sans droits administrateur peut modifier un dossier.</summary>
    internal static class FolderWriteAccess
    {
        private const FileSystemRights WriteRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership;

        // TrustedInstaller n'a pas de WellKnownSidType : son SID est fixe sur toutes les machines.
        private const string TrustedInstaller =
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

        /// <summary>En cas de doute (droits illisibles), répond « non » pour ne pas alerter à tort.</summary>
        public static bool IsWritableWithoutElevation(string directory)
        {
            try
            {
                return new DirectoryInfo(directory).GetAccessControl()
                    .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>()
                    .Any(rule => rule.AccessControlType == AccessControlType.Allow
                        && (rule.FileSystemRights & WriteRights) != 0
                        && !IsPrivileged((SecurityIdentifier)rule.IdentityReference));
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("folder-write-access", "Droits du dossier illisibles", ex);
                return false;
            }
        }

        private static bool IsPrivileged(SecurityIdentifier sid)
            => sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
            || sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid)
            || sid.Value.Equals(TrustedInstaller, StringComparison.Ordinal);
    }
}
