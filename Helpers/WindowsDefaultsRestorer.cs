using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Optimisation_Tool.Helpers;

public enum RestoreStepState
{
    Ok,
    Skipped,
    Error
}

public sealed record RestoreStepResult(
    string Group,
    string Name,
    RestoreStepState State,
    string Detail);

public sealed class RestoreDefaultsReport
{
    public List<RestoreStepResult> Steps { get; } = new();
    public bool NeedsRestart { get; set; }

    public int OkCount => Steps.Count(s => s.State == RestoreStepState.Ok);
    public int SkippedCount => Steps.Count(s => s.State == RestoreStepState.Skipped);
    public int ErrorCount => Steps.Count(s => s.State == RestoreStepState.Error);
}

public static class WindowsDefaultsRestorer
{
    public static RestoreDefaultsReport RestoreAll(Action<string>? log = null)
    {
        var report = new RestoreDefaultsReport();
        report.Steps.Add(new RestoreStepResult(
            "Sécurité",
            "Restauration globale",
            RestoreStepState.Skipped,
            "Aucune modification : Tweakly ne possède pas un instantané complet et vérifiable de l'état précédent pour chaque réglage."));

        foreach (var step in report.Steps)
        {
            var prefix = step.State switch
            {
                RestoreStepState.Ok => "OK",
                RestoreStepState.Skipped => "ignore",
                _ => "erreur"
            };
            log?.Invoke($"Défauts Windows : {prefix} - {step.Group} / {step.Name} - {step.Detail}");
        }

        return report;
    }

    private static void RestoreCpu(RestoreDefaultsReport report)
    {
        Step(report, "CPU", "Plan d'alimentation", () =>
        {
            if (!PowerPlanManager.TrySetUltimate(false, out string result))
                throw new InvalidOperationException(result);
            return result;
        });

        Step(report, "CPU", "Power Throttling", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
                "PowerThrottlingOff");
            return "Override supprimé, Windows gère le bridage normalement.";
        });

        Step(report, "CPU", "SystemResponsiveness", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.LocalMachine,
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                "SystemResponsiveness",
                RegistryValueLogic.SystemResponsivenessDefault);
            return $"{RegistryValueLogic.SystemResponsivenessDefault}.";
        });

        Step(report, "CPU", "Memory Integrity (HVCI)", () =>
        {
            VerifiedRegistry.DeleteValue(
                Registry.LocalMachine,
                @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity",
                "Enabled");
            report.NeedsRestart = true;
            return "Override supprimé, Windows reprend son comportement par défaut.";
        });
    }

    private static void RestoreWindows(RestoreDefaultsReport report)
    {
        Step(report, "Windows", "HAGS", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers",
                "HwSchMode");
            report.NeedsRestart = true;
            return "Override supprimé, Windows reprend son comportement par défaut.";
        });

        Step(report, "Windows", "Barre de jeu Xbox", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR",
                "AppCaptureEnabled", 1);
            VerifiedRegistry.SetDword(
                Registry.CurrentUser,
                @"System\GameConfigStore",
                "GameDVR_Enabled", 1);
            return "Activée.";
        });

        Step(report, "Windows", "Enregistrement DVR", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR",
                "HistoricalCaptureEnabled", 1);
            return "Activé.";
        });

        Step(report, "Windows", "Priorité GPU jeux", () =>
        {
            const string path =
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
            VerifiedRegistry.SetDword(Registry.LocalMachine, path, "GPU Priority", 8);
            VerifiedRegistry.SetDword(Registry.LocalMachine, path, "Priority", 2);
            VerifiedRegistry.SetString(Registry.LocalMachine, path, "Scheduling Category", "Medium");
            VerifiedRegistry.SetString(Registry.LocalMachine, path, "SFIO Priority", "Normal");
            return "8 / 2 / Medium / Normal.";
        });

        Step(report, "Windows", "Mode MSI GPU", () =>
        {
            if (!GpuMsiMode.TryGetRegistryPath(out _))
                return Skip("Aucun GPU PCI compatible avec le mode MSI n'a été trouvé.");

            return Skip("Valeur définie par le pilote GPU; réglage laissé intact.");
        });

        Step(report, "Windows", "Mode Jeu", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.CurrentUser,
                @"Software\Microsoft\GameBar",
                "AutoGameModeEnabled");
            return "Override supprimé, comportement Windows par défaut.";
        });

        Step(report, "Windows", "Jeux fenêtres", () =>
        {
            const string subKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            if (key == null) return "Aucun override DirectX présent.";

            var raw = key.GetValue("DirectXUserGlobalSettings") as string;
            if (string.IsNullOrWhiteSpace(raw)) return "Aucun override DirectX présent.";

            var updated = RegistryValueLogic.SetSemicolonValue(
                raw, "SwapEffectUpgradeEnable", null);
            if (updated == null)
                VerifiedRegistry.DeleteValue(
                    Registry.CurrentUser, subKey, "DirectXUserGlobalSettings");
            else
                VerifiedRegistry.SetString(
                    Registry.CurrentUser, subKey, "DirectXUserGlobalSettings", updated);

            return "Override SwapEffectUpgradeEnable retiré.";
        });

        Step(report, "Windows", "Popups accessibilité", () =>
        {
            RestoreAccessibilityHotkey("StickyKeys", 510);
            RestoreAccessibilityHotkey("ToggleKeys", 62);
            RestoreAccessibilityHotkey("Keyboard Response", 126);
            return "Raccourcis clavier réactivés.";
        });
    }

    private static void RestoreNetwork(RestoreDefaultsReport report)
    {
        Step(report, "Réseau", "Nagle", () =>
        {
            if (!NetworkOptimizationSettings.TrySetNagle(false, out string result))
                throw new InvalidOperationException(result);
            return result;
        });

        Step(report, "Réseau", "DNS", () =>
        {
            if (!NetworkOptimizationSettings.TrySetDns(false, out string result))
                throw new InvalidOperationException(result);
            return result;
        });

        Step(report, "Réseau", "Mise en veille adaptateurs", () =>
        {
            if (!NetworkAdapterPower.TrySet(false, out string result))
                throw new InvalidOperationException(result);
            return result;
        });

        Step(report, "Réseau", "WPAD", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp",
                "DisableWpad");
            return "Override retiré.";
        });

        Step(report, "Réseau", "NetworkThrottlingIndex", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.LocalMachine,
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                "NetworkThrottlingIndex",
                RegistryValueLogic.NetworkThrottlingDefault);
            report.NeedsRestart = true;
            return $"{RegistryValueLogic.NetworkThrottlingDefault}, redémarrage conseillé.";
        });
    }

    private static void RestorePrivacy(RestoreDefaultsReport report)
    {
        Step(report, "Confidentialite", "Télémétrie Windows", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                "AllowTelemetry");
            RestoreServiceStart("DiagTrack", "auto", 2);
            RestoreServiceStart("dmwappushservice", "demand", 3);
            return "Stratégie retirée, services remis en type de démarrage standard.";
        });

        Step(report, "Confidentialite", "Identifiant publicitaire", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
                "Enabled", 1);
            return "Activé.";
        });

        Step(report, "Confidentialite", "Historique d'activité", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Policies\Microsoft\Windows\System",
                "EnableActivityFeed");
            return "Stratégie retirée.";
        });

        Step(report, "Confidentialite", "Recherche Bing", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Search",
                "BingSearchEnabled");
            return "Override retiré.";
        });

        Step(report, "Confidentialite", "Personnalisation de saisie", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.CurrentUser,
                @"SOFTWARE\Microsoft\InputPersonalization",
                "RestrictImplicitInkCollection");
            VerifiedRegistry.DeleteValue(Registry.CurrentUser,
                @"SOFTWARE\Microsoft\InputPersonalization",
                "RestrictImplicitTextCollection");
            return "Overrides retirés.";
        });

        Step(report, "Confidentialite", "Localisation", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors",
                "DisableLocation");
            return "Stratégie retirée.";
        });

        Step(report, "Confidentialite", "Rapports d'erreurs Windows", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting",
                "Disabled");
            RestoreServiceStart("WerSvc", "demand", 3);
            return "Stratégie retirée, service remis en manuel.";
        });

        Step(report, "Confidentialite", "Expériences personnalisées", () =>
        {
            VerifiedRegistry.SetDword(
                Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Privacy",
                "TailoredExperiencesWithDiagnosticDataEnabled", 1);
            return "Activées.";
        });

        Step(report, "Confidentialite", "Inventaire applications", () =>
        {
            VerifiedRegistry.DeleteValue(Registry.LocalMachine,
                @"SOFTWARE\Policies\Microsoft\Windows\AppCompat",
                "DisableInventory");
            return "Stratégie retirée.";
        });
    }

    private static void RestoreAppsTouchedByTweakly(RestoreDefaultsReport report)
    {
        Step(report, "Applications", "Accélération matérielle Discord", () =>
        {
            if (Process.GetProcessesByName("Discord").Length > 0)
                return Skip("Discord est ouvert, fichier laissé intact.");

            var path = FindDiscordSettingsPath();
            if (path == null) return Skip("settings.json introuvable.");

            JsonSettingsEditor.SetBooleanAtomically(path, "enableHardwareAcceleration", true);
            return "Activée.";
        });

        Step(report, "Applications", "Overlay Steam", () =>
        {
            if (Process.GetProcessesByName("steam").Length > 0)
                return Skip("Steam est ouvert, fichier laissé intact.");

            var path = FindSteamLocalConfigPath();
            if (path == null) return Skip("localconfig.vdf introuvable.");

            var content = File.ReadAllText(path);
            if (!Regex.IsMatch(content, @"""EnableGameOverlay""\s+""\d"""))
                return Skip("Entrée EnableGameOverlay introuvable.");

            // Écriture en deux temps puis relecture : une coupure ne peut pas laisser un fichier Steam tronqué.
            Pages.PageWindows.SetSteamOverlay(path, disabled: false);
            return "Activé.";
        });
    }

    private static void Step(RestoreDefaultsReport report, string group, string name, Func<string> action)
    {
        try
        {
            var detail = action();
            report.Steps.Add(new RestoreStepResult(group, name, RestoreStepState.Ok, detail));
        }
        catch (RestoreSkippedException ex)
        {
            report.Steps.Add(new RestoreStepResult(group, name, RestoreStepState.Skipped, ex.Message));
        }
        catch (Exception ex)
        {
            report.Steps.Add(new RestoreStepResult(group, name, RestoreStepState.Error, ex.Message));
        }
    }

    private static string Skip(string detail) => throw new RestoreSkippedException(detail);

    private static void RestoreAccessibilityHotkey(string subKey, int defaultValue)
    {
        var path = $@"HKEY_CURRENT_USER\Control Panel\Accessibility\{subKey}";
        var raw = Registry.GetValue(path, "Flags", null)?.ToString();
        var flags = int.TryParse(raw, out var parsed) ? parsed : defaultValue;
        VerifiedRegistry.SetString(
            Registry.CurrentUser,
            $@"Control Panel\Accessibility\{subKey}",
            "Flags",
            RegistryValueLogic.EnsureBits(flags, 0x4).ToString());
    }

    private static void RestoreServiceStart(string name, string startType, int expected)
    {
        using RegistryKey? service = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Services\{name}");
        if (service == null) return;

        RunCmd("sc", $"config \"{name}\" start= {startType}", 10_000);
        if (!VerifiedRegistry.IsDword(
                Registry.LocalMachine,
                $@"SYSTEM\CurrentControlSet\Services\{name}",
                "Start",
                expected))
            throw new InvalidOperationException(
                $"Windows n'a pas conservé le type de démarrage du service {name}.");
    }

    private static void RunCmd(string exe, string args, int timeoutMs)
    {
        ProcessCommandResult result = ProcessCommand.Run(exe, args, timeoutMs);
        if (!result.Success)
        {
            string detail = !string.IsNullOrWhiteSpace(result.Error)
                ? result.Error
                : !string.IsNullOrWhiteSpace(result.Output)
                    ? result.Output.Trim()
                    : $"code {result.ExitCode}";
            if (result.TimedOut)
                throw new TimeoutException($"{exe} : {detail}");
            throw new InvalidOperationException($"{exe} : {detail}");
        }
    }

    private static string? FindDiscordSettingsPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var path = Path.Combine(appData, "discord", "settings.json");
        return File.Exists(path) ? path : null;
    }

    private static string? FindSteamLocalConfigPath()
    {
        try
        {
            var steamPath = Registry.GetValue(
                @"HKEY_CURRENT_USER\SOFTWARE\Valve\Steam", "SteamPath", null)?.ToString();
            if (steamPath == null) return null;

            var userdata = Path.Combine(steamPath, "userdata");
            if (!Directory.Exists(userdata)) return null;

            foreach (var userDir in Directory.GetDirectories(userdata))
            {
                var vdf = Path.Combine(userDir, "config", "localconfig.vdf");
                if (File.Exists(vdf)) return vdf;
            }
        }
        catch { }

        return null;
    }

    private sealed class RestoreSkippedException(string message) : Exception(message);
}
