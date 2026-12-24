using System.Collections.Generic;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Codes d'écran bleu courants, avec la piste habituelle. Une piste n'est pas une preuve.</summary>
    internal static class BugCheckNames
    {
        private static readonly Dictionary<uint, (string Name, string Lead)> Names = new()
        {
            [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "pilote défaillant ou mémoire instable"),
            [0x1A] = ("MEMORY_MANAGEMENT", "mémoire vive instable ou défectueuse"),
            [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "pilote défaillant"),
            [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "pilote défaillant, souvent graphique"),
            [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "mémoire instable ou pilote défaillant"),
            [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "disque ou câble défaillant"),
            [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "pilote défaillant"),
            [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "pilote bloqué lors d'une mise en veille"),
            [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "pilote défaillant, souvent réseau"),
            [0xEF] = ("CRITICAL_PROCESS_DIED", "fichiers système ou disque"),
            [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "processeur instable (overclocking, tension, BIOS)"),
            [0x116] = ("VIDEO_TDR_FAILURE", "carte graphique ou son pilote"),
            [0x119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR", "carte graphique ou son pilote"),
            [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "erreur matérielle : processeur, mémoire ou PCIe"),
            [0x133] = ("DPC_WATCHDOG_VIOLATION", "un pilote a bloqué le processeur trop longtemps, souvent stockage, réseau ou carte graphique"),
            [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "pilote défaillant ou mémoire instable"),
            [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "disque ou mémoire"),
        };

        public static string Describe(uint code)
        {
            if (code == 0) return "Code non enregistré.";
            return Names.TryGetValue(code, out (string Name, string Lead) known)
                ? $"0x{code:X} ({known.Name}). Piste habituelle : {known.Lead}."
                : $"0x{code:X}.";
        }
    }
}
