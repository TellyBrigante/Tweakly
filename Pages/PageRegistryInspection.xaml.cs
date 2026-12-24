using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using RegistryRepair.Core;
using RegistryRepair.Windows;
using RegistryWindowsIdentity = RegistryRepair.Core.WindowsIdentity;

namespace Optimisation_Tool.Pages;

public partial class PageRegistryInspection : UserControl
{
    private bool _scanRunning;

    public PageRegistryInspection()
    {
        InitializeComponent();
    }

    private async void BtnAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (_scanRunning || _removalRunning || _historyLoading)
            return;

        _scanRunning = true;
        ClearRemovableResidues();
        BtnAnalyze.IsEnabled = false;
        BtnRecover.IsEnabled = false;
        ResultsPanel.Children.Clear();
        EmptyState.Visibility = Visibility.Collapsed;
        PbScan.Visibility = Visibility.Visible;
        PbScan.Value = 0;
        TxtScanPercent.Text = "0 %";
        TxtScanTitle.Text = "Analyse du registre en cours";
        TxtScanStage.Text = "Préparation de l'analyse…";
        ResetCounters();

        try
        {
            RegistryWindowsIdentity windows = ReadWindowsIdentity();
            var backend = new WindowsRegistryBackend();
            var inspector = new RegistryContextInspector(
                backend,
                WindowsAssociationResolver.QueryCurrentDefault);
            RegistryScanResult scan = await Task.Run(() =>
            {
                IReadOnlyList<RegistryInspectionFinding> registryFindings = inspector.Inspect(
                    windows,
                    progress => ReportProgress(new RegistryInspectionProgress(
                        progress.CompletedStages,
                        7,
                        progress.CompletedStages == progress.TotalStages
                            ? "Software residues"
                            : progress.Stage)));
                var residueInspector = new RegistrySoftwareResidueInspector(
                    backend,
                    WindowsSoftwareResiduePathProbe.Probe,
                    WindowsSoftwareResiduePathProbe.ProbeProduct);
                IReadOnlyList<SoftwareResidueFinding> residues = residueInspector.Inspect(windows);
                RegistryInspectionFinding[] combined = registryFindings
                    .Concat(VisibleResidueFindings(residues))
                    .ToArray();
                ReportProgress(new RegistryInspectionProgress(7, 7, "Complete"));
                return new RegistryScanResult(combined, residues);
            });

            RegisterRemovableResidues(scan.Residues);
            RenderResults(scan.Findings);
            TxtScanTitle.Text = scan.Findings.Count == 0
                ? "Aucun écart détecté dans le périmètre analysé"
                : $"{scan.Findings.Count} constat{(scan.Findings.Count > 1 ? "s" : string.Empty)} à examiner";
            TxtScanStage.Text = "7 zones analysées · aucune valeur modifiée\n" + ResidueScanSummary(scan.Residues);
            PbScan.Value = 100;
            TxtScanPercent.Text = "100 %";
        }
        catch (Exception exception)
        {
            TxtScanTitle.Text = "Analyse interrompue";
            TxtScanStage.Text = "Le registre n'a pas été modifié. " + exception.Message;
            TxtScanStage.SetResourceReference(ForegroundProperty, "ThCrit");
            EmptyState.Visibility = Visibility.Visible;
        }
        finally
        {
            _scanRunning = false;
            await RefreshRemovalHistoryAsync();
            BtnAnalyze.IsEnabled = true;
            PbScan.Visibility = Visibility.Collapsed;
        }
    }

    private void ReportProgress(RegistryInspectionProgress progress)
    {
        Dispatcher.Invoke(() =>
        {
            double percent = progress.TotalStages == 0
                ? 0
                : progress.CompletedStages * 100d / progress.TotalStages;
            PbScan.Value = percent;
            TxtScanPercent.Text = $"{percent:0} %";
            TxtScanStage.Text = StageName(progress.Stage);
        });
    }

    private void RenderResults(IReadOnlyList<RegistryInspectionFinding> findings)
    {
        int malformed = findings.Count(item => item.Assessment == RegistryInspectionAssessment.CertainAnomaly);
        int review = findings.Count(item => item.Assessment == RegistryInspectionAssessment.Unusual);
        int unreadable = findings.Count(item => item.Assessment == RegistryInspectionAssessment.Information);
        TxtTotal.Text = findings.Count.ToString();
        TxtMalformed.Text = malformed.ToString();
        TxtReview.Text = review.ToString();
        TxtUnreadable.Text = unreadable.ToString();

        if (findings.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            SetEmptyState(
                "Aucun écart détecté",
                "Ce résultat couvre uniquement les zones documentées analysées par Tweakly.");
            return;
        }

        EmptyState.Visibility = Visibility.Collapsed;
        foreach (IGrouping<RegistryInspectionCategory, RegistryInspectionFinding> group in
                 findings.GroupBy(item => item.Category))
        {
            var category = new TextBlock
            {
                Text = CategoryName(group.Key).ToUpperInvariant(),
                FontFamily = (FontFamily)FindResource("AppFont"),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, ResultsPanel.Children.Count == 0 ? 0 : 12, 0, 7),
            };
            category.SetResourceReference(ForegroundProperty, "ThTextDim");
            ResultsPanel.Children.Add(category);

            foreach (RegistryInspectionFinding finding in group)
                ResultsPanel.Children.Add(BuildFindingCard(finding));
        }
        UpdateResidueSelection();
    }

    private static IEnumerable<RegistryInspectionFinding> VisibleResidueFindings(
        IReadOnlyList<SoftwareResidueFinding> residues)
    {
        foreach (SoftwareResidueFinding residue in residues.Where(
                     item => item.State == SoftwareResidueState.PotentialResidue))
        {
            yield return new RegistryInspectionFinding(
                "SOFTWARE_RESIDUE_CANDIDATE",
                RegistryInspectionCategory.SoftwareResidue,
                RegistryInspectionStatus.Review,
                residue.Address,
                "A software registration references local paths confirmed missing.",
                residue.Evidence,
                residue.Source);
        }

        SoftwareResidueFinding[] unverifiable = residues
            .Where(item => item.State == SoftwareResidueState.Unverifiable)
            .ToArray();
        if (unverifiable.Length == 0)
            yield break;

        yield return new RegistryInspectionFinding(
            "SOFTWARE_RESIDUE_SCAN_PARTIAL",
            RegistryInspectionCategory.SoftwareResidue,
            RegistryInspectionStatus.Informational,
            unverifiable[0].Address,
            "Some registrations could not be classified safely and were not treated as residues.",
            new[] { $"Unverifiable entries={unverifiable.Length}",
                "No unverifiable entry is eligible for automatic correction." }
                .Concat(unverifiable.Select(item => FormatAddress(item.Address) + "\n" +
                    string.Join("\n", item.Evidence.Select(EvidenceText))))
                .ToArray(),
            unverifiable[0].Source);
    }

    private static string ResidueScanSummary(IReadOnlyList<SoftwareResidueFinding> residues) =>
        $"{residues.Count(item => item.State == SoftwareResidueState.PotentialResidue)} résidu(s) potentiel(s) · " +
        $"{residues.Count(item => item.State == SoftwareResidueState.InstallerRegistrationPresent)} enregistrement(s) Windows Installer confirmé(s) · " +
        $"{residues.Count(item => item.State == SoftwareResidueState.ReferencedPathPresent)} référence(s) présente(s) · " +
        $"{residues.Count(item => item.State == SoftwareResidueState.Unverifiable)} entrée(s) non classée(s)";

    private Border BuildFindingCard(
        RegistryInspectionFinding finding,
        FrameworkElement? actionOverride = null)
    {
        var card = new Border
        {
            Style = (Style)FindResource("RegistryCard"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var content = new StackPanel();
        card.Child = content;

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border status = BuildStatusPill(finding.Assessment);
        header.Children.Add(status);

        var title = new TextBlock
        {
            Text = FindingTitle(finding.Code),
            FontFamily = (FontFamily)FindResource("AppFont"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 12, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        title.SetResourceReference(ForegroundProperty, "ThTextTitle");
        Grid.SetColumn(title, 1);
        header.Children.Add(title);

        FrameworkElement action = actionOverride ?? BuildFindingAction(finding);
        Grid.SetColumn(action, 2);
        header.Children.Add(action);
        content.Children.Add(header);

        var address = new TextBlock
        {
            Text = FormatAddress(finding.Address),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0),
        };
        address.SetResourceReference(ForegroundProperty, "ThTextDim");
        content.Children.Add(address);

        int visibleEvidenceCount = finding.Code == "SOFTWARE_RESIDUE_SCAN_PARTIAL" ? 2 : finding.Evidence.Count;
        foreach (string evidence in finding.Evidence.Take(visibleEvidenceCount).Where(item => !string.IsNullOrWhiteSpace(item)))
        {
            var line = new TextBlock
            {
                Text = "• " + EvidenceText(evidence),
                FontFamily = (FontFamily)FindResource("AppFont"),
                FontSize = 10.8,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            line.SetResourceReference(ForegroundProperty, "ThTextBody");
            content.Children.Add(line);
        }

        if (finding.Code == "SOFTWARE_RESIDUE_SCAN_PARTIAL" && finding.Evidence.Count > 2)
        {
            var details = new TextBox
            {
                Text = string.Join("\r\n\r\n", finding.Evidence.Skip(2).Select(EvidenceText)),
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MinHeight = 90,
                MaxHeight = 300,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10,
                Margin = new Thickness(0, 6, 0, 0),
            };
            details.SetResourceReference(ForegroundProperty, "ThTextBody");
            var expander = new Expander
            {
                Header = "DÉTAIL DES ENTRÉES NON CLASSÉES",
                Content = details,
                FontFamily = (FontFamily)FindResource("AppFont"),
                FontSize = 10.8,
                Margin = new Thickness(0, 9, 0, 0),
            };
            expander.SetResourceReference(ForegroundProperty, "ThTextBody");
            content.Children.Add(expander);
        }

        var source = new TextBlock
        {
            FontFamily = (FontFamily)FindResource("AppFont"),
            FontSize = 10,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var link = new Hyperlink(new Run("Documentation Microsoft"))
        {
            NavigateUri = finding.Source,
        };
        link.SetResourceReference(TextElement.ForegroundProperty, "ThAccentIcon");
        link.RequestNavigate += (_, args) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                TxtScanStage.Text = "Impossible d'ouvrir la documentation Microsoft.";
                TxtScanStage.SetResourceReference(ForegroundProperty, "ThWarn");
                Helpers.AppLog.Error("Registre Windows : ouverture de la documentation", ex);
            }
            args.Handled = true;
        };
        source.Inlines.Add(link);
        content.Children.Add(source);
        return card;
    }

    private Border BuildStatusPill(RegistryInspectionAssessment assessment)
    {
        string text;
        string foreground;
        string background;
        string border;
        switch (assessment)
        {
            case RegistryInspectionAssessment.CertainAnomaly:
                text = "ANOMALIE CERTAINE";
                foreground = "ThCrit";
                background = "ThCritTint";
                border = "ThCritBorderTint";
                break;
            case RegistryInspectionAssessment.Unusual:
                text = "INHABITUEL";
                foreground = "ThWarn";
                background = "ThWarnTint";
                border = "ThWarnBorderTint";
                break;
            default:
                text = "INFORMATION";
                foreground = "ThTextBody";
                background = "ThPill";
                border = "ThBorder";
                break;
        }

        var label = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)FindResource("AppFont"),
            FontSize = 9,
            FontWeight = FontWeights.Bold,
        };
        label.SetResourceReference(ForegroundProperty, foreground);
        var pill = new Border
        {
            Child = label,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 4, 8, 4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        pill.SetResourceReference(BackgroundProperty, background);
        pill.SetResourceReference(BorderBrushProperty, border);
        return pill;
    }

    private void ResetCounters()
    {
        TxtTotal.Text = "—";
        TxtMalformed.Text = "—";
        TxtReview.Text = "—";
        TxtUnreadable.Text = "—";
        TxtScanStage.SetResourceReference(ForegroundProperty, "ThTextDim");
    }

    private void SetEmptyState(string title, string detail)
    {
        if (EmptyState.Child is not StackPanel panel || panel.Children.Count < 3)
            return;
        if (panel.Children[1] is TextBlock titleBlock)
            titleBlock.Text = title;
        if (panel.Children[2] is TextBlock detailBlock)
            detailBlock.Text = detail;
    }

    private static RegistryWindowsIdentity ReadWindowsIdentity()
    {
        int build = Environment.OSVersion.Version.Build;
        string edition = "Unknown";
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                writable: false);
            string? buildText = Convert.ToString(key?.GetValue("CurrentBuildNumber"));
            if (int.TryParse(buildText, out int parsedBuild))
                build = parsedBuild;
            edition = Convert.ToString(key?.GetValue("EditionID"))?.Trim() ?? edition;
        }
        catch
        {
            // The contextual inspector only needs the build metadata for display/rule scope.
        }

        return new RegistryWindowsIdentity(build, edition, Environment.Is64BitOperatingSystem);
    }

    private static string StageName(string stage) => stage switch
    {
        "Startup entries" => "Entrées de démarrage",
        "AppInit" => "Chargement AppInit",
        "Image File Execution Options" => "Options d'exécution des applications",
        "Winlogon" => "Ouverture de session Windows",
        "Windows services" => "Services Windows",
        "File associations" => "Associations de fichiers",
        "Software residues" => "Résidus de logiciels",
        "Complete" => "Analyse terminée",
        _ => stage,
    };

    private static string CategoryName(RegistryInspectionCategory category) => category switch
    {
        RegistryInspectionCategory.Startup => "Démarrage automatique",
        RegistryInspectionCategory.AppInit => "AppInit",
        RegistryInspectionCategory.ImageFileExecutionOptions => "Options d'exécution",
        RegistryInspectionCategory.Winlogon => "Ouverture de session",
        RegistryInspectionCategory.Service => "Services Windows",
        RegistryInspectionCategory.FileAssociation => "Associations de fichiers",
        RegistryInspectionCategory.SoftwareResidue => "Résidus de logiciels",
        _ => category.ToString(),
    };

    private static string FindingTitle(string code) => code switch
    {
        "STARTUP_VALUE_MALFORMED" => "Entrée de démarrage illisible",
        "STARTUP_COMMAND_EMPTY" => "Commande de démarrage vide",
        "STARTUP_COMMAND_TOO_LONG" => "Commande de démarrage trop longue",
        "STARTUP_KEY_UNREADABLE" => "Zone de démarrage inaccessible",
        "APPINIT_LOAD_FLAG_MALFORMED" => "Activation AppInit invalide",
        "APPINIT_DLL_LIST_MALFORMED" => "Liste AppInit illisible",
        "APPINIT_SIGNATURE_FLAG_MALFORMED" => "Contrôle de signature AppInit invalide",
        "APPINIT_DLLS_ACTIVE" => "Chargement AppInit actif",
        "APPINIT_KEY_UNREADABLE" => "Configuration AppInit inaccessible",
        "IFEO_DEBUGGER_MALFORMED" => "Débogueur IFEO illisible",
        "IFEO_DEBUGGER_CONFIGURED" => "Débogueur IFEO configuré",
        "IFEO_KEY_UNREADABLE" or "IFEO_IMAGE_KEY_UNREADABLE" => "Configuration IFEO inaccessible",
        "WINLOGON_VALUE_MALFORMED" => "Valeur Winlogon illisible",
        "WINLOGON_SHELL_REVIEW" => "Shell Windows personnalisé",
        "WINLOGON_USERINIT_REVIEW" => "Commande Userinit personnalisée",
        "WINLOGON_KEY_UNREADABLE" => "Configuration Winlogon inaccessible",
        "SERVICE_CONTROL_SET_MALFORMED" => "ControlSet actif invalide",
        "SERVICE_START_MALFORMED" => "Mode de démarrage de service invalide",
        "SERVICE_TYPE_MALFORMED" => "Type de service invalide",
        "SERVICE_IMAGE_PATH_MALFORMED" => "Chemin de service illisible",
        "SERVICE_CONTROL_SET_UNREADABLE" or "SERVICE_ROOT_UNREADABLE" or "SERVICE_KEY_UNREADABLE" => "Configuration de service inaccessible",
        "FILE_ASSOCIATION_VALUE_MALFORMED" => "Association de fichier illisible",
        "FILE_ASSOCIATION_PROGID_MISSING" => "Association historique non résolue",
        "FILE_ASSOCIATION_PROGID_UNREADABLE" => "Programme associé non vérifiable",
        "FILE_ASSOCIATION_LEGACY_REFERENCE" => "Ancienne association remplacée",
        "FILE_ASSOCIATION_NO_EFFECTIVE_DEFAULT" => "Aucune application par défaut",
        "FILE_ASSOCIATION_EFFECTIVE_PROGID_MISSING" => "Association actuelle non résolue",
        "FILE_ASSOCIATION_EFFECTIVE_PROGID_UNREADABLE" or "FILE_ASSOCIATION_EFFECTIVE_UNAVAILABLE" => "Association actuelle non vérifiable",
        "FILE_ASSOCIATION_ROOT_UNREADABLE" or "FILE_ASSOCIATION_KEY_UNREADABLE" => "Associations de fichiers inaccessibles",
        "SOFTWARE_RESIDUE_CANDIDATE" => "Résidu logiciel potentiel",
        "SOFTWARE_RESIDUE_REMOVED" => "Clé supprimée et sauvegardée",
        "SOFTWARE_RESIDUE_SCAN_PARTIAL" => "Entrées non classées",
        _ => code,
    };

    private static string EvidenceText(string evidence) => evidence
        .Replace("Type=", "Type : ", StringComparison.Ordinal)
        .Replace("Bytes=", "Taille : ", StringComparison.Ordinal)
        .Replace("Characters=", "Caractères : ", StringComparison.Ordinal)
        .Replace("Documented maximum=", "Maximum documenté : ", StringComparison.Ordinal)
        .Replace("Service=", "Service : ", StringComparison.Ordinal)
        .Replace("Extension=", "Extension : ", StringComparison.Ordinal)
        .Replace("Legacy ProgID=", "Ancien ProgID : ", StringComparison.Ordinal)
        .Replace("Effective ProgID=", "ProgID actuel : ", StringComparison.Ordinal)
        .Replace("ProgID=", "ProgID : ", StringComparison.Ordinal)
        .Replace("A registered OpenWith candidate is available.", "Une application enregistrée reste proposée dans « Ouvrir avec ».", StringComparison.Ordinal)
        .Replace("Windows has a registered effective association.", "Windows utilise une autre association enregistrée.", StringComparison.Ordinal)
        .Replace("Windows has no effective default association for this extension.", "Windows n'a aucune application par défaut pour cette extension.", StringComparison.Ordinal)
        .Replace("Unverifiable entries=", "Entrées non vérifiables : ", StringComparison.Ordinal)
        .Replace("No unverifiable entry is eligible for automatic correction.", "Aucune entrée non vérifiable ne peut être corrigée automatiquement.", StringComparison.Ordinal)
        .Replace("Application=", "Logiciel : ", StringComparison.Ordinal)
        .Replace("Installer-managed or system entry: product ownership must be verified separately.", "Inscription gérée par un installateur ou un composant : conservée, appartenance non confirmée.", StringComparison.Ordinal)
        .Replace("Installation location or uninstall command is missing, malformed or ambiguous.", "Dossier d'installation ou commande de désinstallation manquant, illisible ou ambigu.", StringComparison.Ordinal)
        .Replace("App Paths target is missing, malformed or not an explicit local path.", "Chemin d'application manquant, illisible ou non résolu.", StringComparison.Ordinal)
        .Replace("App Paths target type is outside this detector's scope.", "Type de cible non pris en charge par cette détection.", StringComparison.Ordinal)
        .Replace("Installer registration could not be ruled out; the entry is retained.", "Une inscription d'installateur ne peut pas être exclue : entrée conservée.", StringComparison.Ordinal)
        .Replace("The uninstaller is outside the declared installation folder; ownership is unresolved.", "Désinstalleur extérieur au dossier déclaré : appartenance non confirmée.", StringComparison.Ordinal)
        .Replace("A DropTarget registration requires a separate COM ownership check.", "Inscription DropTarget : appartenance COM non vérifiée, entrée conservée.", StringComparison.Ordinal)
        .Replace("System path retained: absence is not proof of a software residue.", "Chemin Windows protégé : une absence ne prouve pas un résidu logiciel.", StringComparison.Ordinal)
        .Replace("Parent path is redirected or is not a directory; entry retained.", "Dossier parent redirigé ou chemin invalide : entrée conservée.", StringComparison.Ordinal)
        .Replace("Parent path could not be verified:", "Dossier parent non vérifiable :", StringComparison.Ordinal)
        .Replace("Windows Installer: product not registered in the queried context.", "Windows Installer : produit non enregistré dans le contexte interrogé.", StringComparison.Ordinal)
        .Replace("Installer verification unavailable:", "Vérification Windows Installer indisponible :", StringComparison.Ordinal)
        .Replace("Installer verification failed:", "Vérification Windows Installer échouée :", StringComparison.Ordinal)
        .Replace(" is malformed.", " est illisible.", StringComparison.Ordinal)
        .Replace(" cannot be resolved unambiguously.", " ne peut pas être résolu sans ambiguïté.", StringComparison.Ordinal)
        .Replace("Missing executable: potential residue, not proof of uninstallation or permission to delete the key.", "Exécutable absent : résidu potentiel, sans preuve suffisante pour supprimer la clé.", StringComparison.Ordinal)
        .Replace("Declared folder and related executable are missing; uninstallation itself is not proven.", "Le dossier déclaré et les exécutables associés sont absents ; la désinstallation n'est pas prouvée.", StringComparison.Ordinal)
        .Replace(": Missing. Path not found.", " : absent. Chemin introuvable.", StringComparison.Ordinal)
        .Replace("Image=", "Application : ", StringComparison.Ordinal)
        .Replace("Debugger=", "Débogueur : ", StringComparison.Ordinal)
        .Replace("Configured value=", "Valeur configurée : ", StringComparison.Ordinal)
        .Replace("Configured DLLs=", "DLL configurées : ", StringComparison.Ordinal);

    private static string FormatAddress(RegistryAddress address)
    {
        string hive = address.Hive == RegistryHiveId.LocalMachine ? "HKLM" : "HKCU";
        string view = address.View == RegistryViewId.Registry64 ? "64 bits" : "32 bits";
        string value = string.IsNullOrEmpty(address.ValueName) ? "(par défaut)" : address.ValueName;
        return $"{hive}\\{address.KeyPath}  ·  {value}  ·  {view}";
    }
}
