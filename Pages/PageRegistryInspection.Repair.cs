using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RegistryRepair.Core;
using RegistryRepair.Windows;

namespace Optimisation_Tool.Pages;

public partial class PageRegistryInspection
{
    private static readonly byte[] JournalEntropy =
        Encoding.UTF8.GetBytes("Tweakly.RegistryRepair.KeyRemoval.v1");

    private readonly Dictionary<string, SoftwareResidueFinding> _removableResidues =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _residueButtons =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _removalGate = new(1, 1);
    private bool _removalRunning;
    private bool _historyLoading;
    private int _pendingRemovalCount;

    private async void PageRegistryInspection_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_scanRunning && !_removalRunning)
            await RefreshRemovalHistoryAsync();
    }

    private async Task RefreshRemovalHistoryAsync()
    {
        if (_historyLoading)
            return;

        _historyLoading = true;
        BtnAnalyze.IsEnabled = false;
        BtnRecover.IsEnabled = false;
        _pendingRemovalCount = 0;
        RemovalHistoryPanel.IsEnabled = false;
        UpdateResidueSelection();
        try
        {
            var history = await Task.Run(async () =>
            {
                if (!Directory.Exists(Helpers.PathLayout.RegistryRepairJournal) ||
                    !Directory.EnumerateFiles(Helpers.PathLayout.RegistryRepairJournal, "*.json").Any())
                    return (Committed: (IReadOnlyList<RegistryKeyRemovalTransaction>)Array.Empty<RegistryKeyRemovalTransaction>(),
                        Blocking: (IReadOnlyList<RegistryKeyRemovalTransaction>)Array.Empty<RegistryKeyRemovalTransaction>());

                byte[] key = ReadJournalKey(Helpers.PathLayout.RegistryRepairJournalKey);
                try
                {
                    using var journal = new FileRegistryKeyRemovalJournal(
                        Helpers.PathLayout.RegistryRepairJournal,
                        key);
                    return (Committed: await journal.GetCommittedAsync(CancellationToken.None).ConfigureAwait(false),
                        Blocking: await journal.GetBlockingAsync(CancellationToken.None).ConfigureAwait(false));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            });

            IReadOnlyList<RegistryKeyRemovalTransaction> transactions = history.Committed;
            _pendingRemovalCount = history.Blocking.Count(item => item.State is
                RegistryKeyRemovalState.Prepared or RegistryKeyRemovalState.UndoPrepared);
            int failedCount = history.Blocking.Count - _pendingRemovalCount;
            TxtRecoveryStatus.Text = $"{_pendingRemovalCount} opération(s) interrompue(s) à restaurer." +
                (failedCount == 0 ? string.Empty :
                    $" {failedCount} restauration(s) non confirmée(s) ; les clés concernées restent protégées contre un nouveau nettoyage.");
            TxtRecoveryStatus.SetResourceReference(ForegroundProperty, failedCount == 0 ? "ThWarn" : "ThCrit");
            RecoverySection.Visibility = history.Blocking.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            RemovalHistoryPanel.Children.Clear();
            foreach (RegistryKeyRemovalTransaction transaction in transactions.OrderByDescending(item => item.CreatedAt))
            {
                var button = new Button
                {
                    Content = "RESTAURER",
                    Style = (Style)FindResource("SecondaryBtnStyle"),
                    FontSize = 9,
                    Padding = new Thickness(10, 5, 10, 5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = new ResidueActionState(null, transaction.Id),
                };
                button.SetResourceReference(ForegroundProperty, "ThAccentIcon");
                button.Click += BtnResidueAction_Click;
                var finding = new RegistryInspectionFinding(
                    "SOFTWARE_RESIDUE_REMOVED",
                    RegistryInspectionCategory.SoftwareResidue,
                    RegistryInspectionStatus.Informational,
                    transaction.Address,
                    "Registry key removal verified.",
                    [$"Suppression du {transaction.CreatedAt.ToLocalTime():dd/MM/yyyy HH:mm}."],
                    new Uri(transaction.Source));
                RemovalHistoryPanel.Children.Add(BuildFindingCard(finding, button));
            }

            TxtRemovalHistoryStatus.Text = $"{transactions.Count} suppression(s) disponible(s) pour restauration.";
            TxtRemovalHistoryStatus.SetResourceReference(ForegroundProperty, "ThTextDim");
            RemovalHistorySection.Visibility = transactions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception exception)
        {
            _pendingRemovalCount = 0;
            RecoverySection.Visibility = Visibility.Collapsed;
            RemovalHistoryPanel.Children.Clear();
            RemovalHistorySection.Visibility = Visibility.Visible;
            TxtRemovalHistoryStatus.Text = "Historique non vérifiable : " + exception.Message;
            TxtRemovalHistoryStatus.SetResourceReference(ForegroundProperty, "ThCrit");
            Helpers.AppLog.Error("Registre Windows : lecture de l'historique des suppressions", exception);
        }
        finally
        {
            _historyLoading = false;
            RemovalHistoryPanel.IsEnabled = true;
            BtnAnalyze.IsEnabled = !_scanRunning && !_removalRunning;
            BtnRecover.IsEnabled = _pendingRemovalCount > 0 && !_scanRunning && !_removalRunning;
            UpdateResidueSelection();
        }
    }

    private async void BtnRecover_Click(object sender, RoutedEventArgs e)
    {
        if (_scanRunning || _removalRunning || _historyLoading || _pendingRemovalCount == 0)
            return;

        MessageBoxResult confirmation = MessageBox.Show(
            "Restaurer les clés sauvegardées des nettoyages interrompus ?\n\n" +
            "Tweakly remettra les clés depuis leurs sauvegardes, sans écraser les données " +
            "modifiées depuis. Aucune nouvelle suppression ne sera effectuée.",
            "Restaurer un nettoyage interrompu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        _removalRunning = true;
        BtnAnalyze.IsEnabled = false;
        BtnRecover.IsEnabled = false;
        ClearRemovableResidues();
        ResultsPanel.Children.Clear();
        ResetCounters();
        EmptyState.Visibility = Visibility.Visible;
        SetEmptyState("Analyse à relancer", "Relance l'analyse après la restauration des sauvegardes.");
        TxtScanPercent.Text = "—";
        TxtScanTitle.Text = "Restauration en cours";
        TxtScanStage.Text = "Restauration des clés sauvegardées…";
        try
        {
            int recoveredCount = await RecoverInterruptedRemovalsAsync();
            TxtScanTitle.Text = "Restauration terminée";
            TxtScanStage.Text = recoveredCount == 0
                ? "Aucune opération interrompue à restaurer."
                : $"{recoveredCount} opération(s) restaurée(s) et vérifiée(s).";
            TxtScanStage.SetResourceReference(ForegroundProperty, "ThOk");
        }
        catch (Exception exception)
        {
            TxtScanTitle.Text = "Restauration non confirmée";
            TxtScanStage.Text = "La restauration n'a pas pu être confirmée : " + exception.Message;
            TxtScanStage.SetResourceReference(ForegroundProperty, "ThCrit");
            Helpers.AppLog.Error("Registre Windows : récupération demandée des opérations interrompues", exception);
        }
        finally
        {
            _removalRunning = false;
            await RefreshRemovalHistoryAsync();
            BtnAnalyze.IsEnabled = true;
        }
    }

    private FrameworkElement BuildFindingAction(RegistryInspectionFinding finding)
    {
        if (finding.Code == "SOFTWARE_RESIDUE_CANDIDATE" &&
            _removableResidues.TryGetValue(AddressToken(finding.Address), out SoftwareResidueFinding? residue))
        {
            var button = new Button
            {
                Content = "SUPPRIMER",
                Style = (Style)FindResource("SecondaryBtnStyle"),
                FontSize = 9,
                Padding = new Thickness(10, 5, 10, 5),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = new ResidueActionState(residue, null),
            };
            button.SetResourceReference(ForegroundProperty, "ThCrit");
            button.Click += BtnResidueAction_Click;
            _residueButtons[AddressToken(residue.Address)] = button;
            var selection = new CheckBox
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Sélectionner ce résidu pour le nettoyage groupé",
            };
            selection.Checked += (_, _) => UpdateResidueSelection();
            selection.Unchecked += (_, _) => UpdateResidueSelection();
            _residueSelections[AddressToken(residue.Address)] = selection;
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(selection);
            actions.Children.Add(button);
            return actions;
        }

        var readOnly = new TextBlock
        {
            Text = "LECTURE SEULE",
            FontFamily = (FontFamily)FindResource("AppFont"),
            FontSize = 9,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        readOnly.SetResourceReference(ForegroundProperty, "ThAccentIcon");
        readOnly.SetResourceReference(BackgroundProperty, "ThPill");
        return readOnly;
    }

    private async void BtnResidueAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not ResidueActionState action ||
            _removalRunning || _scanRunning || _historyLoading ||
            (action.Finding is null && action.TransactionId is null))
            return;

        if (action.TransactionId is null && action.Finding is SoftwareResidueFinding finding)
        {
            MessageBoxResult confirmation = MessageBox.Show(
                "Supprimer cette inscription du registre ?\n\n" +
                FormatAddress(finding.Address) + "\n\n" +
                "Tweakly vérifiera de nouveau les chemins, sauvegardera la clé complète, " +
                "puis contrôlera sa suppression. Aucun fichier ne sera supprimé.",
                "Résidu logiciel",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
                return;
        }

        _removalRunning = true;
        button.IsEnabled = false;
        BtnAnalyze.IsEnabled = false;
        BtnRecover.IsEnabled = false;
        UpdateResidueSelection();
        await _removalGate.WaitAsync();
        try
        {
            if (action.TransactionId is Guid transactionId)
                await UndoRemovalAsync(button, action, transactionId);
            else
                await RemoveResidueAsync(button, action);
            await RefreshRemovalHistoryAsync();
        }
        catch (Exception exception)
        {
            TxtScanStage.Text = "Action sur le registre interrompue : " + exception.Message;
            TxtScanStage.SetResourceReference(ForegroundProperty, "ThCrit");
            Helpers.AppLog.Error("Registre Windows : suppression ou annulation d'un résidu", exception);
            MessageBox.Show(
                TxtScanStage.Text,
                "Registre Windows",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _removalGate.Release();
            _removalRunning = false;
            button.IsEnabled = button.Tag is ResidueActionState current &&
                (current.Finding is not null || current.TransactionId is not null);
            BtnAnalyze.IsEnabled = true;
            BtnRecover.IsEnabled = _pendingRemovalCount > 0;
            UpdateResidueSelection();
        }
    }

    private async Task RemoveResidueAsync(Button button, ResidueActionState action)
    {
        SoftwareResidueFinding finding = action.Finding
            ?? throw new RegistryRepairException("Aucun résidu sélectionné.");
        RegistryKeyRemovalResult result = await Task.Run(() => WithRemovalEngineAsync(
            async (engine, backend) =>
            {
                var inspector = new RegistrySoftwareResidueInspector(
                    backend,
                    WindowsSoftwareResiduePathProbe.Probe,
                    WindowsSoftwareResiduePathProbe.ProbeProduct);
                SoftwareResidueFinding current = inspector
                    .Inspect(ReadWindowsIdentity())
                    .SingleOrDefault(item =>
                        string.Equals(
                            AddressToken(item.Address),
                            AddressToken(finding.Address),
                            StringComparison.OrdinalIgnoreCase))
                    ?? throw new RegistryRepairException(
                        "L'inscription n'est plus présente. Relance l'analyse.");
                if (current.State != SoftwareResidueState.PotentialResidue)
                    throw new RegistryRepairException(
                        "L'état de l'inscription a changé. Relance l'analyse avant toute suppression.");

                RegistryKeyRemovalCandidate candidate = engine.CaptureCandidate(
                    "SOFTWARE_RESIDUE_CANDIDATE",
                    current.Address,
                    current.Source.AbsoluteUri,
                    string.Join(" | ", current.Evidence));
                return await engine.RemoveAsync(candidate);
            }));

        if (!result.Success)
            throw new RegistryRepairException(result.Message);

        button.Tag = action with { TransactionId = result.Transaction.Id };
        button.Content = "ANNULER";
        button.SetResourceReference(ForegroundProperty, "ThAccentIcon");
        TxtScanStage.Text = "Clé supprimée et vérifiée. L'annulation reste disponible sur cette ligne.";
        TxtScanStage.SetResourceReference(ForegroundProperty, "ThOk");
        Helpers.AppLog.Write("Registre Windows : résidu supprimé et sauvegarde transactionnelle vérifiée.");
    }

    private async Task UndoRemovalAsync(
        Button button,
        ResidueActionState action,
        Guid transactionId)
    {
        RegistryKeyRemovalUndoResult result = await Task.Run(() => WithRemovalEngineAsync(
            (engine, _) => engine.UndoAsync(transactionId)));
        if (!result.Success)
            throw new RegistryRepairException(result.Message);

        button.Tag = action with { TransactionId = null };
        button.Content = action.Finding is null ? "RESTAURÉE" : "SUPPRIMER";
        button.SetResourceReference(ForegroundProperty, "ThCrit");
        if (_residueButtons.TryGetValue(AddressToken(result.Transaction.Address), out Button? residueButton) &&
            residueButton.Tag is ResidueActionState residueAction &&
            residueAction.TransactionId == transactionId)
        {
            residueButton.Tag = residueAction with { TransactionId = null };
            residueButton.Content = "SUPPRIMER";
            residueButton.SetResourceReference(ForegroundProperty, "ThCrit");
        }
        TxtScanStage.Text = "Clé restaurée depuis la sauvegarde et vérifiée.";
        TxtScanStage.SetResourceReference(ForegroundProperty, "ThOk");
        Helpers.AppLog.Write("Registre Windows : annulation vérifiée d'une suppression de résidu.");
    }

    private async Task<int> RecoverInterruptedRemovalsAsync()
    {
        if (!Directory.Exists(Helpers.PathLayout.RegistryRepairJournal) ||
            !Directory.EnumerateFiles(Helpers.PathLayout.RegistryRepairJournal, "*.json").Any())
            return 0;

        await _removalGate.WaitAsync();
        try
        {
            IReadOnlyList<RegistryKeyRemovalTransaction> recovered = await Task.Run(() =>
                WithRemovalEngineAsync((engine, _) => engine.RecoverIncompleteAsync()));
            RegistryKeyRemovalTransaction? unresolved = recovered.FirstOrDefault(item =>
                item.State is RegistryKeyRemovalState.RollbackFailed or RegistryKeyRemovalState.UndoFailed);
            if (unresolved is not null)
                throw new RegistryRepairException(
                    "Une opération interrompue n'a pas pu être restaurée depuis sa sauvegarde.");
            if (recovered.Count > 0)
                Helpers.AppLog.Write(
                    $"Registre Windows : {recovered.Count} opération(s) interrompue(s) restaurée(s) et vérifiée(s).");
            return recovered.Count;
        }
        finally
        {
            _removalGate.Release();
        }
    }

    private static async Task<T> WithRemovalEngineAsync<T>(
        Func<RegistryKeyRemovalEngine, WindowsRegistryBackend, Task<T>> action)
    {
        byte[] key = LoadOrCreateJournalKey();
        try
        {
            using var journal = new FileRegistryKeyRemovalJournal(
                Helpers.PathLayout.RegistryRepairJournal,
                key);
            var backend = new WindowsRegistryBackend();
            var engine = new RegistryKeyRemovalEngine(backend, journal);
            return await action(engine, backend).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] LoadOrCreateJournalKey()
    {
        string keyPath = Helpers.PathLayout.RegistryRepairJournalKey;
        if (File.Exists(keyPath))
            return ReadJournalKey(keyPath);
        if (Directory.Exists(Helpers.PathLayout.RegistryRepairJournal) &&
            Directory.EnumerateFiles(Helpers.PathLayout.RegistryRepairJournal, "*.json").Any())
            throw new RegistryRepairException(
                "La clé protégeant l'historique du registre est absente. Aucune nouvelle opération n'est autorisée.");

        Directory.CreateDirectory(Helpers.PathLayout.RegistryRepairDirectory);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[]? protectedKey = null;
        string temporary = keyPath + ".tmp";
        try
        {
            protectedKey = ProtectedData.Protect(
                key,
                JournalEntropy,
                DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(
                temporary,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                stream.Write(protectedKey);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, keyPath, overwrite: false);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        finally
        {
            if (protectedKey is not null)
                CryptographicOperations.ZeroMemory(protectedKey);
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static byte[] ReadJournalKey(string path)
    {
        byte[] protectedKey = File.ReadAllBytes(path);
        try
        {
            byte[] key = ProtectedData.Unprotect(
                protectedKey,
                JournalEntropy,
                DataProtectionScope.CurrentUser);
            if (key.Length == 32)
                return key;
            CryptographicOperations.ZeroMemory(key);
            throw new RegistryRepairException("La clé protégeant l'historique du registre est invalide.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedKey);
        }
    }

    private void ClearRemovableResidues()
    {
        _removableResidues.Clear();
        _residueButtons.Clear();
        _residueSelections.Clear();
        ResidueBatchSection.Visibility = Visibility.Collapsed;
        TxtResidueBatchResult.Text = "";
    }

    private void RegisterRemovableResidues(IReadOnlyList<SoftwareResidueFinding> residues)
    {
        foreach (SoftwareResidueFinding residue in residues.Where(
                     item => item.State == SoftwareResidueState.PotentialResidue))
            _removableResidues[AddressToken(residue.Address)] = residue;
    }

    private static string AddressToken(RegistryAddress address)
    {
        RegistryAddress normalized = address.Normalize();
        return $"{normalized.Hive}|{normalized.View}|{normalized.KeyPath}";
    }

    private sealed record RegistryScanResult(
        IReadOnlyList<RegistryInspectionFinding> Findings,
        IReadOnlyList<SoftwareResidueFinding> Residues);

    private sealed record ResidueActionState(
        SoftwareResidueFinding? Finding,
        Guid? TransactionId);
}
