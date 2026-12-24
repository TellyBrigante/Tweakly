using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.Pages
{
    // ── Modèle ligne ─────────────────────────────────────────────────────────

    public sealed class FreshAppItem : INotifyPropertyChanged
    {
        private bool   _sel    = false;
        private string _status = "—";

        public string Name     { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string WingetId { get; set; } = "";
        public string WingetSource { get; set; } = WingetCli.CommunitySource;
        public string Version  { get; set; } = "";

        public bool IsSelected
        {
            get => _sel;
            set { _sel = value; OnPropChanged(); }
        }
        public string Status
        {
            get => _status;
            set { _status = value; OnPropChanged(); OnPropChanged(nameof(StatusRole)); }
        }

        public string StatusRole => Status switch
        {
            var s when s.StartsWith("✓") => "ThOk",
            var s when s.StartsWith("✗") => "ThCrit",
            "En cours…"                  => "ThAccentIcon",
            "En attente"                 => "ThTextDim",
            _                            => "ThTextBody",
        };

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropChanged([CallerMemberName] string? n = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    // ── Modèles JSON manifest ─────────────────────────────────────────────────

    internal sealed class ManifestData
    {
        [JsonPropertyName("date")]    public string              Date    { get; set; } = "";
        [JsonPropertyName("machine")] public string              Machine { get; set; } = "";
        [JsonPropertyName("apps")]    public List<ManifestEntry> Apps    { get; set; } = new();
    }

    internal sealed class ManifestEntry
    {
        [JsonPropertyName("name")]     public string Name     { get; set; } = "";
        [JsonPropertyName("publisher")] public string Publisher { get; set; } = "";
        [JsonPropertyName("wingetId")] public string WingetId { get; set; } = "";
        [JsonPropertyName("source")] public string Source { get; set; } = WingetCli.CommunitySource;
        [JsonPropertyName("version")]  public string Version  { get; set; } = "";
    }

    // ── Page ──────────────────────────────────────────────────────────────────

    public partial class PageFresh : UserControl
    {
        private enum PageMode { Save, Restore }

        private readonly MainWindow _main;
        private PageMode _mode  = PageMode.Save;
        private int      _step  = 1;  // 1-basé
        private string   _zipPath = "";
        private CancellationTokenSource? _cts;
        private bool _operationRunning;

        private readonly ObservableCollection<FreshAppItem> _saveItems    = new();
        private readonly ObservableCollection<FreshAppItem> _restoreItems = new();

        // Noms des hints par mode et étape
        private static readonly string[] SaveHints =
        {
            "Coche les applications à conserver. Tweakly enregistre uniquement leurs identifiants Winget vérifiés dans un pack portable.",
            "Création du manifest Winget en cours. Aucun installeur local n'est téléchargé ni intégré.",
            "ZIP créé avec succès — copie ce fichier sur une clé USB ou un stockage externe avant de formater.",
        };

        private static readonly string[] RestoreHints =
        {
            "Sélectionne le fichier ZIP généré par Tweakly. Il contient uniquement le manifest des identifiants Winget vérifiés.",
            "Extraction du manifest depuis le ZIP en cours…",
            "Paquets identifiés par leur ID Winget. Versions notées dans le pack ; installation de la dernière version disponible depuis winget.",
            "Installation en cours — chaque app est installée via Winget. Ne ferme pas Tweakly.",
        };

        public PageFresh(MainWindow main) : this(main, startScan: true) { }

        internal PageFresh(MainWindow main, bool startScan)
        {
            _main = main;
            InitializeComponent();

            DgSaveApps.ItemsSource    = _saveItems;
            DgRestApps.ItemsSource    = _restoreItems;

            _saveItems.CollectionChanged    += (_, e) => { SubscribeItems(e); UpdateSaveButton(); };
            _restoreItems.CollectionChanged += (_, e) => { SubscribeItems(e); UpdateInstallButton(); };

            // Démarrage en mode Save, étape 1
            SetMode(PageMode.Save, 1, startScan: startScan);
        }

        private void SubscribeItems(NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems == null) return;
            foreach (FreshAppItem item in e.NewItems)
                item.PropertyChanged += (_, _) =>
                {
                    if (_mode == PageMode.Save)    UpdateSaveButton();
                    else                           UpdateInstallButton();
                };
        }

        // ═════════════════════════════════════════════════════════════════════
        // NAVIGATION MODE / ÉTAPE
        // ═════════════════════════════════════════════════════════════════════

        private void SetMode(PageMode mode, int step, bool startScan = false)
        {
            if (_operationRunning && mode != _mode) return;
            _mode = mode;
            _step = step;

            // Toggle buttons
            SetToggleActive(BtnModeSave,    mode == PageMode.Save);
            SetToggleActive(BtnModeRestore, mode == PageMode.Restore);

            // Steppers
            StepperSave.Visibility    = mode == PageMode.Save    ? Visibility.Visible : Visibility.Collapsed;
            StepperRestore.Visibility = mode == PageMode.Restore ? Visibility.Visible : Visibility.Collapsed;

            UpdateStepper();
            UpdateHint();
            ShowStep();

            if (startScan && mode == PageMode.Save && _saveItems.Count == 0)
                _ = StartScanAsync();
        }

        private void GoToStep(int step) => SetMode(_mode, step);

        private static void SetToggleActive(Button btn, bool active)
        {
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, "ThTabSel");
                btn.SetResourceReference(ForegroundProperty, "ThWhite");
                btn.SetResourceReference(BorderBrushProperty, "ThTabSel");
            }
            else
            {
                btn.SetResourceReference(BackgroundProperty, "ThSecBtn");
                btn.SetResourceReference(ForegroundProperty, "ThTextNav");
                btn.SetResourceReference(BorderBrushProperty, "ThBorder");
            }
        }

        // ═════════════════════════════════════════════════════════════════════
        // STEPPER — mise à jour visuelle
        // ═════════════════════════════════════════════════════════════════════

        private void UpdateStepper()
        {
            if (_mode == PageMode.Save)
            {
                UpdateStepDot(SS1Dot, SS1Num, SS1Lbl, 1);
                UpdateStepDot(SS2Dot, SS2Num, SS2Lbl, 2);
                UpdateStepDot(SS3Dot, SS3Num, SS3Lbl, 3);
                UpdateStepLine(SS1Line, 2);
                UpdateStepLine(SS2Line, 3);
            }
            else
            {
                UpdateStepDot(RS1Dot, RS1Num, RS1Lbl, 1);
                UpdateStepDot(RS2Dot, RS2Num, RS2Lbl, 2);
                UpdateStepDot(RS3Dot, RS3Num, RS3Lbl, 3);
                UpdateStepDot(RS4Dot, RS4Num, RS4Lbl, 4);
                UpdateStepLine(RS1Line, 2);
                UpdateStepLine(RS2Line, 3);
                UpdateStepLine(RS3Line, 4);
            }
        }

        private void UpdateStepDot(Border dot, TextBlock num, TextBlock lbl, int stepN)
        {
            if (_step > stepN)
            {
                // Terminé — vert
                dot.SetResourceReference(Border.BackgroundProperty, "ThOk");
                dot.SetResourceReference(Border.BorderBrushProperty, "ThOk");
                num.Text = "✓";
                num.SetResourceReference(TextBlock.ForegroundProperty, "ThWhite");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "ThOk");
            }
            else if (_step == stepN)
            {
                // Actif — bleu
                dot.SetResourceReference(Border.BackgroundProperty, "ThTabSel");
                dot.SetResourceReference(Border.BorderBrushProperty, "ThAccentIcon");
                num.Text = stepN.ToString();
                num.SetResourceReference(TextBlock.ForegroundProperty, "ThWhite");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "ThTextTitle");
            }
            else
            {
                // Futur — gris (thémé : neutre dans les deux modes)
                dot.SetResourceReference(Border.BackgroundProperty, "ThTrack");
                dot.SetResourceReference(Border.BorderBrushProperty, "ThBorder");
                num.Text = stepN.ToString();
                num.SetResourceReference(TextBlock.ForegroundProperty, "ThTextDim");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "ThTextDim");
            }
        }

        private void UpdateStepLine(Border line, int activatesAtStep)
        {
            line.SetResourceReference(Border.BackgroundProperty, _step >= activatesAtStep ? "ThOk" : "ThBorder");
        }

        // ═════════════════════════════════════════════════════════════════════
        // AFFICHAGE PANNEAUX + HINTS
        // ═════════════════════════════════════════════════════════════════════

        private void UpdateHint()
        {
            var hints = _mode == PageMode.Save ? SaveHints : RestoreHints;
            TxtHint.Text = (_step >= 1 && _step <= hints.Length) ? hints[_step - 1] : "";
        }

        private void ShowStep()
        {
            // Cacher tout
            PanelS1.Visibility = PanelS2.Visibility = PanelS3.Visibility = Visibility.Collapsed;
            PanelR1.Visibility = PanelR2.Visibility = PanelR3.Visibility = PanelR4.Visibility = Visibility.Collapsed;

            if (_mode == PageMode.Save)
            {
                switch (_step)
                {
                    case 1: PanelS1.Visibility = Visibility.Visible; break;
                    case 2: PanelS2.Visibility = Visibility.Visible; break;
                    case 3: PanelS3.Visibility = Visibility.Visible; break;
                }
            }
            else
            {
                switch (_step)
                {
                    case 1: PanelR1.Visibility = Visibility.Visible; break;
                    case 2: PanelR2.Visibility = Visibility.Visible; break;
                    case 3: PanelR3.Visibility = Visibility.Visible; break;
                    case 4: PanelR4.Visibility = Visibility.Visible; break;
                }
            }
        }

        // ═════════════════════════════════════════════════════════════════════
        // TOGGLE MODE
        // ═════════════════════════════════════════════════════════════════════

        private void BtnModeSave_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning || _mode == PageMode.Save) return;
            SetMode(PageMode.Save, 1, startScan: _saveItems.Count == 0);
        }

        private void BtnModeRestore_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning || _mode == PageMode.Restore) return;
            SetMode(PageMode.Restore, 1);
        }

        // ═════════════════════════════════════════════════════════════════════
        // SAVE — ÉTAPE 1 : SCAN WINGET
        // ═════════════════════════════════════════════════════════════════════

        private async Task StartScanAsync()
        {
            if (!TryBeginOperation()) return;
            try
            {
                _saveItems.Clear();
                BtnSaveSelectAll.IsEnabled = BtnSaveDeselectAll.IsEnabled = false;
                BtnDownload.IsEnabled = false;

                // ── Phase 1 : Registre Windows (toujours dispo) ──────────────────
                TxtHint.Text = "Lecture du registre…";
                var regApps = await Task.Run(LoadFromRegistry);

                if (regApps.Count == 0)
                {
                    TxtHint.Text = "Aucune application trouvée dans le registre.";
                    return;
                }

                // ── Phase 2 : IDs Winget (optionnel) ─────────────────────────────
                TxtHint.Text = $"{regApps.Count} app(s) trouvée(s) — récupération des IDs Winget…";
                var (idMap, wingetAvailable) = await Task.Run(BuildWingetIdMap);

                int withId = 0;
                foreach (var reg in regApps)
                {
                    var hasId = idMap.TryGetValue(reg.Name, out var entry);
                    var item = new FreshAppItem
                    {
                        Name       = reg.Name,
                        Publisher  = reg.Publisher,
                        WingetId   = hasId ? entry.id  : "",
                        WingetSource = WingetCli.CommunitySource,
                        // Winget écrit « Unknown » quand il ne connaît pas la version.
                        Version    = hasId && entry.ver.Length > 0 && entry.ver != "Unknown" ? entry.ver : reg.Version,
                        IsSelected = false,
                        Status     = hasId ? "—" : "— Sans Winget ID",
                    };
                    _saveItems.Add(item);
                    if (hasId) withId++;
                }

                var wingetNote = !wingetAvailable
                    ? " (Winget indisponible — aucun ID assigné)"
                    : withId == 0
                    ? " — aucune app reconnue par le catalogue Winget"
                    : $" dont {withId} téléchargeables via Winget";

                TxtHint.Text = $"{regApps.Count} application(s) chargée(s){wingetNote}. Coche celles à inclure dans le ZIP.";
                _main.Log($"Pack Réinstallation : {regApps.Count} app(s) registre, {withId} ID(s) Winget.");
            }
            catch (Exception ex)
            {
                _saveItems.Clear();
                TxtHint.Text = "Lecture des applications impossible : " + ex.Message;
                AppLog.Error("Pack Réinstallation : analyse des applications", ex);
            }
            finally { EndOperation(); }
        }

        // ── Registre : toutes les apps installées ────────────────────────────

        private static List<FreshAppItem> LoadFromRegistry()
        {
            return InstalledApplicationInventory.Read()
                .Select(app => new FreshAppItem
                {
                    Name = app.Name,
                    Publisher = app.Publisher,
                    Version = app.Version,
                })
                .ToList();
        }

        // ── Winget : dictionnaire Nom→(ID, Version) du catalogue ─────────────

        private static (Dictionary<string, (string id, string ver)> map, bool available) BuildWingetIdMap()
        {
            var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (string.IsNullOrWhiteSpace(RunWingetCommand("--version")))
                {
                    AppLog.WriteOnce("fresh-winget-version", "Pack Réinstallation : Winget indisponible.");
                    return (map, false);
                }

                // Essai 1 : --source winget (catalogue uniquement, pas les entrées ARP)
                // Essai 2 : sans --source (fallback pour winget < 1.6)
                foreach (var args in new[]
                {
                    "list --source winget --accept-source-agreements --disable-interactivity",
                    "list --accept-source-agreements --disable-interactivity",
                })
                {
                    var raw = RunWingetCommand(args);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        ParseWingetOutputToMap(raw, map);
                        if (map.Count > 0) break;   // on a des résultats → stop
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("fresh-winget-map", "Pack Réinstallation : catalogue Winget indisponible", ex);
                return (map, false);
            }

            return (map, true);
        }

        private static string RunWingetCommand(string arguments)
        {
            string tempOutput = Path.Combine(Path.GetTempPath(), $"tweakly_fresh_wg_{Guid.NewGuid():N}.txt");
            try
            {
                int exitCode = DeElevatedLauncher.StartAndWait(
                    WindowsSystemTools.PathFor("cmd.exe"),
                    $"/d /c chcp 65001 > nul && winget.exe {arguments} > \"{tempOutput}\" 2>&1",
                    60_000);
                string userOutput = File.Exists(tempOutput)
                    ? Regex.Replace(File.ReadAllText(tempOutput, Encoding.UTF8), @"\x1B\[[0-9;?]*[A-Za-z]", "")
                    : "";
                if (!string.IsNullOrWhiteSpace(userOutput)) return userOutput;

                AppLog.WriteOnce(
                    "fresh-winget-user-context:" + arguments.Split(' ')[0],
                    $"Pack Réinstallation : Winget utilisateur terminé sans sortie (code {exitCode}).");
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("fresh-winget-user-context", "Pack Réinstallation : contexte Winget utilisateur indisponible", ex);
            }
            finally
            {
                try { File.Delete(tempOutput); } catch { }
            }

            ProcessCommandResult result = ProcessCommand.Run(WingetCli.UserExecutablePath, arguments, 60_000);
            if (result.Success && !string.IsNullOrWhiteSpace(result.Output)) return result.Output;

            string operation = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "commande";
            AppLog.WriteOnce("fresh-winget-command:" + operation,
                $"Pack Réinstallation : Winget {operation} échoué : {result.FailureDescription}");
            return "";
        }

        private static void ParseWingetOutputToMap(string output,
            Dictionary<string, (string id, string ver)> map)
        {
            // Supprimer les codes ANSI (\x1B[...m)
            output = Regex.Replace(output, @"\x1B\[[0-9;]*[a-zA-Z]", "");

            var lines = output.Split('\n');
            int nameCol = -1, idCol = -1, verCol = -1;
            bool past = false;

            foreach (var rawLine in lines)
            {
                var line = rawLine.TrimEnd('\r');

                // Détection de l'en-tête — insensible à la casse, supporte EN/FR
                if (nameCol < 0)
                {
                    // "Id" / "ID" (case-insensitive)
                    var d = line.IndexOf("Id", StringComparison.OrdinalIgnoreCase);
                    if (d < 4) continue;

                    // "Name" (EN) ou "Nom" (FR)
                    var n = line.IndexOf("Name", StringComparison.OrdinalIgnoreCase);
                    if (n < 0) n = line.IndexOf("Nom", StringComparison.OrdinalIgnoreCase);
                    if (n < 0 || d <= n + 2) continue;

                    // "Version"
                    var v = line.IndexOf("Version", StringComparison.OrdinalIgnoreCase);
                    nameCol = n; idCol = d; verCol = v;
                    continue;
                }

                // Séparateur : -, ─ (U+2500), ― (U+2015)
                if (!past)
                {
                    var t = line.TrimStart();
                    if (t.Length > 0 && (t[0] == '-' || t[0] == '─' || t[0] == '―'))
                        past = true;
                    continue;
                }

                if (line.Length <= idCol) continue;

                var name = line.Substring(nameCol,
                    Math.Min(idCol - nameCol, line.Length - nameCol)).Trim();
                var id = line.Substring(idCol)
                             .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                             .FirstOrDefault() ?? "";

                // Garder uniquement les vraies IDs catalogue winget (ex. "7zip.7zip")
                if (string.IsNullOrEmpty(name)) continue;
                if (!WingetCli.IsValidPackageId(id)) continue;

                var ver = "";
                if (verCol > 0 && line.Length > verCol)
                {
                    ver = line.Substring(verCol)
                               .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                               .FirstOrDefault() ?? "";
                    if (ver == "N/A" || ver.StartsWith("<", StringComparison.Ordinal)) ver = "";
                }

                map.TryAdd(name, (id, ver));
            }
        }

        // ── Recherche d'un ID Winget par nom dans le catalogue ────────────────
        // Utilisé pendant le téléchargement pour les apps sans ID pré-assigné.

        private static string SearchWingetId(string appName)
        {
            if (string.IsNullOrWhiteSpace(appName) || appName.Contains('"')) return "";

            try
            {
                var raw = RunWingetCommand(
                    $"search --name \"{appName}\" --exact --source {WingetCli.CommunitySource} " +
                    "--count 2 --accept-source-agreements --disable-interactivity");

                if (string.IsNullOrWhiteSpace(raw)) return "";

                raw = Regex.Replace(raw, @"\x1B\[[0-9;]*[a-zA-Z]", "");

                var lines = raw.Split('\n');
                int nameCol = -1, idCol = -1;
                bool past = false;
                var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var rawLine in lines)
                {
                    var line = rawLine.TrimEnd('\r');

                    if (nameCol < 0)
                    {
                        var d = line.IndexOf("Id", StringComparison.OrdinalIgnoreCase);
                        if (d < 4) continue;
                        var n = line.IndexOf("Name", StringComparison.OrdinalIgnoreCase);
                        if (n < 0) n = line.IndexOf("Nom", StringComparison.OrdinalIgnoreCase);
                        if (n < 0 || d <= n + 2) continue;
                        nameCol = n; idCol = d;
                        continue;
                    }

                    if (!past)
                    {
                        var t = line.TrimStart();
                        if (t.Length > 0 && (t[0] == '-' || t[0] == '─' || t[0] == '―'))
                            past = true;
                        continue;
                    }

                    if (line.Length <= idCol) continue;

                    var name = line.Substring(nameCol,
                        Math.Min(idCol - nameCol, line.Length - nameCol)).Trim();
                    var id = line.Substring(idCol)
                                 .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                                 .FirstOrDefault() ?? "";

                    if (!WingetCli.IsValidPackageId(id)) continue;

                    if (name.Equals(appName, StringComparison.OrdinalIgnoreCase))
                        matches.Add(id);
                }

                return matches.Count == 1 ? matches.Single() : "";
            }
            catch (Exception ex)
            {
                AppLog.ErrorOnce("fresh-winget-search", "Pack Réinstallation : recherche Winget impossible", ex);
            }
            return "";
        }

        // ═════════════════════════════════════════════════════════════════════
        // SAVE — ÉTAPE 2 : TÉLÉCHARGEMENT + ZIP
        // ═════════════════════════════════════════════════════════════════════

        private async void BtnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning) return;
            var selected = _saveItems.Where(i => i.IsSelected).ToList();
            if (selected.Count == 0) return;

            var dlFolder = Path.Combine(Path.GetTempPath(), $"Tweakly-Fresh-{Guid.NewGuid():N}");
            if (!TryBeginOperation()) return;
            try
            {
                await CreatePackAsync(selected, dlFolder);
            }
            catch (Exception ex)
            {
                _zipPath = "";
                GoToStep(3);
                TxtZipTitle.Text = "Préparation du pack échouée";
                TxtZipTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThCrit");
                TxtZipPath.Text = ex.Message;
                AppLog.Error("Pack Réinstallation : création du pack", ex);
            }
            finally
            {
                try
                {
                    _main.ClearTaskbarProgress();
                }
                finally
                {
                    try { if (Directory.Exists(dlFolder)) Directory.Delete(dlFolder, recursive: true); }
                    catch (Exception ex) { AppLog.Error("Pack Réinstallation : nettoyage temporaire", ex); }
                    finally { EndOperation(); }
                }
            }
        }

        private async Task CreatePackAsync(List<FreshAppItem> selected, string dlFolder)
        {
            GoToStep(2);

            Directory.CreateDirectory(dlFolder);

            TxtDlTitle.Text  = "Préparation du pack en cours…";
            TxtDlStatus.Text = $"0 / {selected.Count}";
            SetBar(BarDl, 0, selected.Count);

            _main.Log($"Pack Réinstallation : résolution de {selected.Count} identifiant(s) Winget.");

            int done = 0;
            int downloadFailures = 0;
            foreach (var item in selected)
            {
                // ── Résolution de l'ID Winget ────────────────────────────────
                var wingetId = item.WingetId;

                if (string.IsNullOrEmpty(wingetId))
                {
                    TxtDlApp.Text = $"Recherche catalogue : {item.Name}…";
                    wingetId = await Task.Run(() => SearchWingetId(item.Name));

                    if (!string.IsNullOrEmpty(wingetId))
                    {
                        item.WingetId = wingetId;   // mémoriser pour le manifest
                        _main.Log($"Pack Réinstallation : ID trouvé → {item.Name} = {wingetId}");
                    }
                    else
                    {
                        downloadFailures++;
                        _main.Log($"Pack Réinstallation : {item.Name} — introuvable dans le catalogue, ignoré.");
                        done++;
                        TxtDlStatus.Text = $"{done} / {selected.Count}";
                        SetBar(BarDl, done, selected.Count);
                        continue;
                    }
                }

                if (!WingetCli.IsValidPackageId(wingetId))
                {
                    downloadFailures++;
                    item.Status = "✗ ID Winget invalide";
                    _main.Log($"Pack Réinstallation : ID Winget invalide pour {item.Name}, élément ignoré.");
                    done++;
                    TxtDlStatus.Text = $"{done} / {selected.Count}";
                    SetBar(BarDl, done, selected.Count);
                    continue;
                }

                TxtDlApp.Text = $"Paquet référencé : {wingetId}";
                item.Status = "✓ Référencée";

                done++;
                TxtDlStatus.Text = $"{done} / {selected.Count}";
                SetBar(BarDl, done, selected.Count);
            }

            // Créer le manifest.json dans le dossier temp
            TxtDlApp.Text = "Création du manifest.json…";
            var manifest = new ManifestData
            {
                Date    = DateTime.Now.ToString("o"),
                Machine = Environment.MachineName,
                Apps    = selected
                    .Where(a => WingetCli.IsValidPackageId(a.WingetId))
                    .Select(a => new ManifestEntry
                {
                    Name     = a.Name,
                    Publisher = a.Publisher,
                    WingetId = a.WingetId,
                    Source   = a.WingetSource,
                    Version  = a.Version,
                }).ToList(),
            };
            var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(dlFolder, "manifest.json"), manifestJson, Encoding.UTF8);

            // Créer le ZIP dans Téléchargements
            TxtDlApp.Text = "Compression du ZIP…";
            var downloads  = GetDownloadsDirectory();
            var zipName    = $"Tweakly-FreshInstall-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip";
            _zipPath       = Path.Combine(downloads, zipName);

            bool zipOk = false;
            try
            {
                ZipFile.CreateFromDirectory(dlFolder, _zipPath, CompressionLevel.Optimal, false);
                zipOk = true;
            }
            catch (Exception ex)
            {
                _main.Log($"Pack Réinstallation : erreur ZIP — {ex.Message}");
                _zipPath = "";
            }

            // Étape 3 : afficher résultat
            if (zipOk)
            {
                TxtZipTitle.Text = downloadFailures == 0
                    ? "✓  Pack Winget prêt !"
                    : $"Pack prêt — {downloadFailures} application(s) sans identifiant fiable";
                TxtZipTitle.SetResourceReference(TextBlock.ForegroundProperty,
                    downloadFailures == 0 ? "ThOk" : "ThWarn");
                TxtZipPath.Text        = _zipPath;
                _main.Log($"Pack Réinstallation : ZIP créé → {_zipPath}");
            }
            else
            {
                TxtZipTitle.Text = "✗  Erreur ZIP";
                TxtZipTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThCrit");
                TxtZipPath.Text        = "Le pack n'a pas pu être créé. Consulter le journal.";
            }
            _main.ClearTaskbarProgress();
            GoToStep(3);
        }

        private static string GetDownloadsDirectory()
        {
            Guid folder = new("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path = IntPtr.Zero;
            try
            {
                System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(
                    SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out path));
                return System.Runtime.InteropServices.Marshal.PtrToStringUni(path)
                    ?? throw new IOException("Dossier Téléchargements indisponible.");
            }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path); }
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var target = _zipPath;
            if (File.Exists(target))
                { using var _ = Process.Start(WindowsSystemTools.ExplorerPath, $"/select,\"{target}\""); }
            else if (Directory.Exists(target))
                { using var _ = Process.Start(WindowsSystemTools.ExplorerPath, $"\"{target}\""); }
        }

        private void BtnSaveAgain_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning) return;
            _saveItems.Clear();
            SetMode(PageMode.Save, 1, startScan: true);
        }

        // ═════════════════════════════════════════════════════════════════════
        // RESTORE — ÉTAPE 1 : CHOISIR LE ZIP
        // ═════════════════════════════════════════════════════════════════════

        private void BtnPickZip_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning) return;
            var dlg = new OpenFileDialog
            {
                Title  = "Sélectionner le ZIP de sauvegarde",
                Filter = "ZIP|*.zip",
            };
            if (dlg.ShowDialog() != true) return;

            _zipPath = dlg.FileName;
            TxtPickedZip.Text = dlg.FileName;
            TxtPickedZip.SetResourceReference(TextBlock.ForegroundProperty, "ThOk");
            TxtPickedZip.FontStyle = FontStyles.Normal;
            BtnNextR1.IsEnabled = true;
        }

        private void BtnNextR1_Click(object sender, RoutedEventArgs e) => _ = ReadZipAsync();

        // ═════════════════════════════════════════════════════════════════════
        // RESTORE — ÉTAPE 2 : LECTURE DU MANIFEST
        // ═════════════════════════════════════════════════════════════════════

        private async Task ReadZipAsync()
        {
            if (!TryBeginOperation()) return;
            try
            {
                GoToStep(2);
                _restoreItems.Clear();
                var manifest = await Task.Run(() =>
                {
                    using var zip = ZipFile.OpenRead(_zipPath);
                    var entry = zip.Entries.FirstOrDefault(e => e.Name == "manifest.json")
                        ?? throw new InvalidDataException("manifest.json introuvable dans le ZIP.");
                    if (entry.Length > 2_000_000)
                        throw new InvalidDataException("manifest.json dépasse 2 000 000 octets.");

                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var json = reader.ReadToEnd();
                    return JsonSerializer.Deserialize<ManifestData>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                        ?? throw new InvalidDataException("manifest.json invalide.");
                });

                if (manifest.Apps is null)
                    throw new InvalidDataException("La liste des applications est absente du manifeste.");
                if (manifest.Apps.Count > 1000)
                    throw new InvalidDataException("Le manifeste contient plus de 1 000 applications.");

                foreach (var a in manifest.Apps.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(a.Name) || a.Name.Length > 256)
                        throw new InvalidDataException("Le manifeste contient un nom d'application invalide.");
                    if (!WingetCli.IsValidPackageId(a.WingetId))
                        throw new InvalidDataException($"ID Winget invalide pour {a.Name}.");
                    if (!string.Equals(a.Source, WingetCli.CommunitySource, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Source Winget non prise en charge pour {a.Name}.");
                    if ((a.Publisher?.Length ?? 0) > 256)
                        throw new InvalidDataException($"Éditeur invalide pour {a.Name}.");
                    if ((a.Version?.Length ?? 0) > 128)
                        throw new InvalidDataException($"Version invalide pour {a.Name}.");
                    _restoreItems.Add(new FreshAppItem
                    {
                        // Le libellé fourni par le ZIP n'est pas une identité catalogue vérifiée.
                        Name       = a.WingetId,
                        Publisher  = a.Publisher ?? "",
                        WingetId   = a.WingetId,
                        WingetSource = a.Source,
                        Version    = a.Version ?? "",
                        IsSelected = false,
                        Status     = "—",
                    });
                }

                _main?.Log($"Pack Réinstallation : {manifest.Apps.Count} app(s) lues depuis {Path.GetFileName(_zipPath)}.");
                BtnRestSelectAll.IsEnabled  = true;
                BtnRestDeselectAll.IsEnabled = true;
                GoToStep(3);
            }
            catch (Exception ex)
            {
                _restoreItems.Clear();
                GoToStep(1); // retour si erreur
                TxtHint.Text = $"Erreur : {ex.Message}";
                _main?.Log($"Pack Réinstallation : erreur lecture ZIP — {ex.Message}");
            }
            finally { EndOperation(); }
        }

        // ═════════════════════════════════════════════════════════════════════
        // RESTORE — ÉTAPE 4 : INSTALLATION
        // ═════════════════════════════════════════════════════════════════════

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_operationRunning) return;
            var toInstall = _restoreItems.Where(i => i.IsSelected).ToList();
            if (toInstall.Count == 0) return;

            var operationCts = new CancellationTokenSource();
            if (!TryBeginOperation()) { operationCts.Dispose(); return; }
            CancellationToken token = operationCts.Token;
            _cts = operationCts;

            try
            {
                GoToStep(4);
                TxtInstTitle.Text = "Installation en cours…";
                TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThTextTitle");
                TxtInstStatus.Text = $"0 / {toInstall.Count}";
                SetBar(BarInst, 0, toInstall.Count);
                BtnCancelInst.IsEnabled = true;
                foreach (var item in toInstall)
                {
                    item.Status = "En attente";
                }

                int done = 0;
                foreach (var item in toInstall)
                {
                    if (token.IsCancellationRequested) { item.Status = "— Annulé"; continue; }

                    item.Status         = "En cours…";
                    TxtInstApp.Text     = $"Installation : {item.Name}";
                    SetBar(BarInst, done, toInstall.Count);

                    var (result, debug) = await Task.Run(() => InstallApp(item, token));

                    item.Status = result switch
                    {
                        InstallResult.Ok        => "✓ Installé",
                        InstallResult.Already   => "✓ Déjà présent",
                        InstallResult.Cancelled => "— Annulé",
                        _                       => "✗ Échec",
                    };
                    _main.Log($"Pack Réinstallation : [{item.Status}] {item.Name} — {debug}");
                    done++;
                    TxtInstStatus.Text = $"{done} / {toInstall.Count}";
                }

                SetBar(BarInst, done, toInstall.Count);

                int failed    = toInstall.Count(i => i.Status.StartsWith("✗"));
                int succeeded = toInstall.Count(i => i.Status.StartsWith("✓"));

                if (token.IsCancellationRequested)
                {
                    TxtInstTitle.Text       = $"Annulé — {done} / {toInstall.Count} traitée(s).";
                    TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThCrit");
                }
                else if (failed == 0)
                {
                    TxtInstTitle.Text       = "✓  Tout est installé !";
                    TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThOk");
                }
                else if (succeeded == 0)
                {
                    TxtInstTitle.Text       = $"✗  Échec — {failed} application(s) non installée(s).";
                    TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThCrit");
                }
                else
                {
                    TxtInstTitle.Text       = $"⚠  Partiel — {succeeded} OK, {failed} échec(s).";
                    TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThWarn");
                }

                _main.Log($"Pack Réinstallation : terminé — {succeeded} OK, {failed} échec(s), {done} traitée(s).");
            }
            catch (Exception ex)
            {
                AppLog.Error("Pack Réinstallation : installation", ex);
                TxtInstTitle.Text = "Échec de l'installation.";
                TxtInstTitle.SetResourceReference(TextBlock.ForegroundProperty, "ThCrit");
                _main.Log($"Pack Réinstallation : erreur — {ex.Message}");
            }
            finally
            {
                TxtInstApp.Text = "";
                BtnCancelInst.IsEnabled = false;
                try { _main.ClearTaskbarProgress(); }
                finally
                {
                    if (ReferenceEquals(_cts, operationCts))
                        _cts = null;
                    operationCts.Dispose();
                    EndOperation();
                }
            }
        }

        private void BtnCancelInst_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            BtnCancelInst.IsEnabled = false;
            TxtInstApp.Text = "Annulation en cours…";
        }

        // ═════════════════════════════════════════════════════════════════════
        // INSTALLATION D'UNE APP (identifiant Winget vérifié uniquement)
        // ═════════════════════════════════════════════════════════════════════

        private enum InstallResult { Ok, Already, Failed, Cancelled }

        private static (InstallResult result, string debug) InstallApp(
            FreshAppItem item, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return (InstallResult.Cancelled, "annulé");
            var log = new StringBuilder();

            // codes winget « déjà installé / rien à faire »
            static bool IsAlready(int ec) => WingetCli.IsAlreadyInstalled(ec);

            // ── 1. winget install DÉ-ÉLEVÉ — gère le user-scope ──────────────
            //    winget connaît les bons switches silencieux par paquet et installe
            //    Discord/Spotify dans le bon profil utilisateur (pas en admin).
            if (!string.IsNullOrEmpty(item.WingetId))
            {
                if (!WingetCli.IsValidPackageId(item.WingetId))
                    return (InstallResult.Failed, "ID Winget invalide");
                if (!string.Equals(item.WingetSource, WingetCli.CommunitySource, StringComparison.OrdinalIgnoreCase))
                    return (InstallResult.Failed, "source Winget non prise en charge");

                var args = $"/d /c winget.exe install --id \"{item.WingetId}\" --exact " +
                           $"--source {item.WingetSource} --silent " +
                           "--accept-package-agreements --accept-source-agreements --disable-interactivity";
                try
                {
                    int ec = DeElevatedLauncher.StartAndWait(
                        WindowsSystemTools.PathFor("cmd.exe"),
                        args, 300_000, null, ct);
                    log.Append($"winget-userctx ec={ec}; ");
                    if (ec == 0)            return (InstallResult.Ok,      log.ToString());
                    if (IsAlready(ec))      return (InstallResult.Already, log.ToString());
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return (InstallResult.Cancelled, log + "annulé");
                }
                catch (Exception ex) { log.Append($"winget-userctx err={ex.Message}; "); }
            }

            if (ct.IsCancellationRequested) return (InstallResult.Cancelled, log + "annulé");

            // ── 2. winget install ÉLEVÉ (apps machine-scope qui exigent admin) ─
            if (!string.IsNullOrEmpty(item.WingetId))
            {
                foreach (var scope in new[] { "", "--scope machine" })
                {
                    if (ct.IsCancellationRequested) return (InstallResult.Cancelled, log + "annulé");
                    try
                    {
                        var scopeArg = scope.Length > 0 ? $" {scope}" : "";
                        using var p = Process.Start(new ProcessStartInfo(
                            WingetCli.UserExecutablePath,
                            $"install --id \"{item.WingetId}\" --exact --source {item.WingetSource} " +
                            $"--silent{scopeArg} " +
                            "--accept-package-agreements --accept-source-agreements --disable-interactivity")
                        {
                            UseShellExecute        = false,
                            CreateNoWindow         = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError  = true,
                            StandardOutputEncoding = Encoding.UTF8,
                        });
                        if (p == null) continue;

                        var outTask = p.StandardOutput.ReadToEndAsync();
                        var errTask = p.StandardError.ReadToEndAsync();
                        var elapsed = Stopwatch.StartNew();
                        bool timedOut = false;

                        while (!p.WaitForExit(500))
                        {
                            if (ct.IsCancellationRequested)
                            {
                                try { p.Kill(entireProcessTree: true); }
                                catch (Exception ex) { log.Append($"arrêt impossible={ex.Message}; "); }
                                WaitForInstallerOutput(outTask, errTask, ct);
                                return (InstallResult.Cancelled, log + "annulé");
                            }
                            if (elapsed.ElapsedMilliseconds < 300_000) continue;

                            timedOut = true;
                            try { p.Kill(entireProcessTree: true); }
                            catch (Exception ex) { log.Append($"arrêt après délai impossible={ex.Message}; "); }
                            break;
                        }

                        WaitForInstallerOutput(outTask, errTask, ct);
                        var stdout = outTask.GetAwaiter().GetResult();
                        var stderr = errTask.GetAwaiter().GetResult();
                        if (timedOut)
                        {
                            log.Append("winget-admin délai 300000 ms dépassé; ");
                            continue;
                        }
                        var ec     = p.ExitCode;
                        log.Append($"winget-admin{(scope.Length > 0 ? "(machine)" : "")} ec={ec}; ");
                        if (ec != 0 && !string.IsNullOrWhiteSpace(stderr))
                            log.Append($"erreur={stderr.Trim()}; ");

                        if (ec == 0)       return (InstallResult.Ok,      log.ToString());
                        if (IsAlready(ec)) return (InstallResult.Already, log.ToString());
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return (InstallResult.Cancelled, log + "annulé");
                    }
                    catch (TimeoutException)
                    {
                        return (InstallResult.Failed, log + "winget-admin : lecture des sorties bloquée après 5 s; aucune autre tentative; ");
                    }
                    catch (Exception ex) { log.Append($"winget-admin err={ex.Message}; "); }
                }
            }

            log.Append("installation locale refusée : source non authentifiée; ");
            return (InstallResult.Failed, log.ToString());
        }

        private static void WaitForInstallerOutput(
            Task<string> stdout, Task<string> stderr, CancellationToken ct, int timeoutMs = 5_000)
        {
            Task reads = Task.WhenAll(stdout, stderr);
            try
            {
                reads.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).GetAwaiter().GetResult();
            }
            finally
            {
                _ = reads.ContinueWith(
                    static completed => _ = completed.Exception,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }
        }

#if false
        /// <summary>
        /// Lance un installeur local avec les bons flags silencieux selon son type.
        /// Les .exe sont lancés DÉ-ÉLEVÉS (contexte utilisateur) pour gérer les apps
        /// user-scope comme Discord/Spotify qui refusent l'exécution administrateur.
        /// </summary>
        private static (InstallResult result, string debug) RunLocalInstaller(string file, CancellationToken ct)
        {
            var ext  = Path.GetExtension(file).ToLowerInvariant();
            var name = Path.GetFileName(file);
            var dir  = Path.GetDirectoryName(file);

            try
            {
                // ── MSI : per-machine → msiexec élevé, silencieux ────────────
                if (ext == ".msi")
                {
                    ProcessCommandResult install = ProcessCommand.Run(
                        WindowsSystemTools.PathFor("msiexec.exe"), $"/i \"{file}\" /qn /norestart", 180_000);
                    if (ct.IsCancellationRequested) return (InstallResult.Cancelled, "annulé");
                    return (install.Success ? InstallResult.Ok : InstallResult.Failed,
                            $"msiexec {name} : {(install.Success ? "terminé" : install.FailureDescription)}");
                }

                // ── MSIX / APPX : Add-AppxPackage ────────────────────────────
                if (ext == ".msix" || ext == ".msixbundle")
                {
                    string escapedPath = file.Replace("'", "''", StringComparison.Ordinal);
                    ProcessCommandResult install = ProcessCommand.Run(
                        WindowsSystemTools.PowerShellPath,
                        $"-NoProfile -NonInteractive -Command \"Add-AppxPackage -Path '{escapedPath}'\"",
                        180_000);
                    if (ct.IsCancellationRequested) return (InstallResult.Cancelled, "annulé");
                    return (install.Success ? InstallResult.Ok : InstallResult.Failed,
                            $"Add-AppxPackage {name} : {(install.Success ? "terminé" : install.FailureDescription)}");
                }

                // ── EXE : essais silencieux DÉ-ÉLEVÉS ────────────────────────
                // --silent : Squirrel (Discord), Inno setup
                // /S       : NSIS
                // /silent  : Inno
                // /verysilent : Inno
                foreach (var flag in new[] { "--silent", "/S", "/silent", "/verysilent" })
                {
                    if (ct.IsCancellationRequested) return (InstallResult.Cancelled, "annulé");
                    try
                    {
                        int ec = DeElevatedLauncher.StartAndWait(file, flag, 120_000, dir);
                        if (ec == 0)
                            return (InstallResult.Ok, $"local dé-élevé {name} {flag} ec=0");
                        // ec == -1 (timeout, GUI restée ouverte) ou ec != 0 → flag suivant
                    }
                    catch
                    {
                        // Le token trick a échoué → tenter en élevé silencieux
                        try
                        {
                            using var p = Process.Start(new ProcessStartInfo(file, flag)
                            { UseShellExecute = true });
                            if (p == null) continue;
                            if (!p.WaitForExit(120_000))
                            {
                                try { p.Kill(entireProcessTree: true); }
                                catch (Exception ex) { AppLog.ErrorOnce("fresh-local-installer-kill", "Pack Réinstallation : arrêt d'un installeur expiré impossible", ex); }
                                continue;
                            }
                            if (p.ExitCode == 0)
                                return (InstallResult.Ok, $"local élevé {name} {flag} ec=0");
                        }
                        catch (Exception ex)
                        {
                            AppLog.ErrorOnce("fresh-local-installer-elevated", "Pack Réinstallation : installeur local élevé impossible", ex);
                        }
                    }
                }

                return (InstallResult.Failed, $"local {name} : aucun flag silencieux n'a réussi");
            }
            catch (Exception ex) { return (InstallResult.Failed, $"local {name} erreur: {ex.Message}"); }
        }
#endif

        // ═════════════════════════════════════════════════════════════════════
        // SÉLECTION
        // ═════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Cliquer N'IMPORTE OÙ sur une ligne coche/décoche sa case (demande utilisateur :
        /// forcer le clic dans la petite case n'était pas naturel). Garde anti-double-toggle :
        /// si le clic vient de la CheckBox elle-même, elle gère déjà son état → on ne fait rien.
        /// Branché en PreviewMouseLeftButtonUp sur DgSaveApps ET DgRestApps.
        /// </summary>
        private void Dg_RowClickToggle(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            // Un clic sur du texte peut remonter un ContentElement (Run) : non-visuel →
            // VisualTreeHelper lèverait. On rejoint d'abord l'arbre visuel par le parent logique.
            while (src is System.Windows.ContentElement ce)
                src = System.Windows.LogicalTreeHelper.GetParent(ce);
            for (var d = src; d != null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            {
                if (d is CheckBox) return;                                        // la case gère déjà son clic
                if (d is System.Windows.Controls.Primitives.DataGridColumnHeader) return; // tri en-tête : ne pas cocher
                if (d is DataGridRow row && row.Item is FreshAppItem item)
                {
                    item.IsSelected = !item.IsSelected;
                    return;
                }
            }
        }

        private void BtnSaveSelectAll_Click(object s, RoutedEventArgs e)
        { foreach (var i in _saveItems)    i.IsSelected = true; }

        private void BtnSaveDeselectAll_Click(object s, RoutedEventArgs e)
        { foreach (var i in _saveItems)    i.IsSelected = false; }

        private void BtnRestSelectAll_Click(object s, RoutedEventArgs e)
        { foreach (var i in _restoreItems) i.IsSelected = true; }

        private void BtnRestDeselectAll_Click(object s, RoutedEventArgs e)
        { foreach (var i in _restoreItems) i.IsSelected = false; }

        // ═════════════════════════════════════════════════════════════════════
        // HELPERS
        // ═════════════════════════════════════════════════════════════════════

        private void UpdateSaveButton()
        {
            var n = _saveItems.Count(i => i.IsSelected);
            BtnDownload.IsEnabled = n > 0 && !_operationRunning;
            BtnDownload.Content   = $"CRÉER LE PACK WINGET ({n})";
        }

        private void UpdateInstallButton()
        {
            var n = _restoreItems.Count(i => i.IsSelected);
            BtnInstall.IsEnabled = n > 0 && !_operationRunning;
            BtnInstall.Content   = $"INSTALLER ({n})";
        }

        internal bool TryBeginOperation()
        {
            if (_operationRunning) return false;
            _operationRunning = true;
            BtnModeSave.IsEnabled = BtnModeRestore.IsEnabled = false;
            BtnSaveAgain.IsEnabled = BtnPickZip.IsEnabled = BtnNextR1.IsEnabled = false;
            BtnSaveSelectAll.IsEnabled = BtnSaveDeselectAll.IsEnabled = false;
            BtnRestSelectAll.IsEnabled = BtnRestDeselectAll.IsEnabled = false;
            DgSaveApps.IsEnabled = DgRestApps.IsEnabled = false;
            UpdateSaveButton();
            UpdateInstallButton();
            return true;
        }

        internal void EndOperation()
        {
            _operationRunning = false;
            BtnModeSave.IsEnabled = BtnModeRestore.IsEnabled = true;
            BtnSaveAgain.IsEnabled = BtnPickZip.IsEnabled = true;
            BtnNextR1.IsEnabled = !string.IsNullOrWhiteSpace(_zipPath);
            BtnSaveSelectAll.IsEnabled = BtnSaveDeselectAll.IsEnabled = _saveItems.Count > 0;
            BtnRestSelectAll.IsEnabled = BtnRestDeselectAll.IsEnabled = _restoreItems.Count > 0;
            DgSaveApps.IsEnabled = DgRestApps.IsEnabled = true;
            UpdateSaveButton();
            UpdateInstallButton();
        }

        private void SetBar(Grid bar, int done, int total)
        {
            var pct = total > 0 ? Math.Min(100.0, done * 100.0 / total) : 0;
            bar.ColumnDefinitions[0].Width = new GridLength(pct,       GridUnitType.Star);
            bar.ColumnDefinitions[1].Width = new GridLength(100 - pct, GridUnitType.Star);
            // Sync avec la barre des tâches Windows
            if (done > 0) _main.SetTaskbarProgress(pct);
        }
    }
}
