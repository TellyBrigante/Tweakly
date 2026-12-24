using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RegistryRepair.Core;

namespace Optimisation_Tool.Pages;

public partial class PageRegistryInspection
{
    private readonly Dictionary<string, CheckBox> _residueSelections = new(StringComparer.OrdinalIgnoreCase);
    private bool _updatingResidueSelection;
    private CancellationTokenSource? _batchCancellation;

    private void UpdateResidueSelection()
    {
        if (_updatingResidueSelection) return;
        _updatingResidueSelection = true;
        try
        {
            bool busy = _scanRunning || _removalRunning || _historyLoading;
            int eligible = 0, selected = 0;
            foreach (var (address, selection) in _residueSelections)
            {
                bool available = _residueButtons.TryGetValue(address, out Button? button) &&
                    button.Tag is ResidueActionState { Finding: not null, TransactionId: null };
                selection.IsEnabled = available && !busy;
                if (!available) selection.IsChecked = false;
                else
                {
                    eligible++;
                    if (selection.IsChecked == true) selected++;
                }
                if (button is not null)
                    button.IsEnabled = !busy;
            }
            ResidueBatchSection.Visibility = _residueSelections.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
            TxtResidueSelection.Text = $"{selected} sélectionné(s) / {eligible} résidu(s) disponible(s)";
            ChkAllResidues.IsEnabled = eligible > 0 && !busy;
            ChkAllResidues.IsChecked = selected == 0 ? false : selected == eligible ? true : null;
            BtnCleanResidues.IsEnabled = selected > 0 && !busy;
            BtnStopResidues.IsEnabled = _batchCancellation is { IsCancellationRequested: false };
        }
        finally { _updatingResidueSelection = false; }
    }

    private void ChkAllResidues_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingResidueSelection || _removalRunning || _scanRunning || _historyLoading) return;
        _updatingResidueSelection = true;
        try
        {
            foreach (CheckBox selection in _residueSelections.Values.Where(item => item.IsEnabled))
                selection.IsChecked = ChkAllResidues.IsChecked != false;
        }
        finally { _updatingResidueSelection = false; }
        UpdateResidueSelection();
    }

    private async void BtnCleanResidues_Click(object sender, RoutedEventArgs e)
    {
        if (_scanRunning || _removalRunning || _historyLoading) return;
        var selected = _residueSelections
            .Where(item => item.Value.IsChecked == true &&
                _residueButtons[item.Key].Tag is ResidueActionState { Finding: not null, TransactionId: null })
            .Select(item => _removableResidues[item.Key]).ToArray();
        if (selected.Length == 0) return;
        if (MessageBox.Show(
                $"Supprimer les {selected.Length} inscriptions sélectionnées ?\n\n" +
                "Chaque clé sera vérifiée de nouveau et sauvegardée avant suppression. " +
                "Les fichiers restent intacts. Arrêter laisse la clé en cours se terminer.",
                "Nettoyage du registre", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        using var cancellation = new CancellationTokenSource();
        _batchCancellation = cancellation;
        _removalRunning = true;
        bool gateHeld = false;
        try
        {
            BtnAnalyze.IsEnabled = BtnRecover.IsEnabled = false;
            RemovalHistoryPanel.IsEnabled = false;
            UpdateResidueSelection();
            int completed = 0;
            await _removalGate.WaitAsync();
            gateHeld = true;
            ResidueBatchResult result = await ExecuteResidueBatchAsync(selected, async finding =>
            {
                Button button = _residueButtons[AddressToken(finding.Address)];
                var action = (ResidueActionState)button.Tag;
                await RemoveResidueAsync(button, action);
                TxtResidueBatchResult.Text = $"{++completed} / {selected.Length} clé(s) supprimée(s) et sauvegardée(s).";
                UpdateResidueSelection();
            }, cancellation.Token);
            TxtResidueBatchResult.Text =
                $"{(result.Cancelled ? "Arrêté" : result.Failed > 0 ? "Interrompu" : "Terminé")} : " +
                $"{result.Removed} supprimé(s), {result.Failed} échec(s), {result.Remaining} non traité(s)." +
                (result.Error is null ? "" : " " + result.Error);
            TxtResidueBatchResult.SetResourceReference(ForegroundProperty,
                result.Failed > 0 ? "ThCrit" : result.Cancelled ? "ThWarn" : "ThOk");
            TxtScanStage.Text = TxtResidueBatchResult.Text;
            TxtScanStage.SetResourceReference(ForegroundProperty,
                result.Failed > 0 ? "ThCrit" : result.Cancelled ? "ThWarn" : "ThOk");
            Helpers.AppLog.Write("Registre Windows : " + TxtResidueBatchResult.Text);
        }
        catch (Exception exception)
        {
            TxtResidueBatchResult.Text = "Nettoyage interrompu : " + exception.Message;
            TxtResidueBatchResult.SetResourceReference(ForegroundProperty, "ThCrit");
            TxtScanStage.Text = TxtResidueBatchResult.Text;
            TxtScanStage.SetResourceReference(ForegroundProperty, "ThCrit");
            Helpers.AppLog.Error("Registre Windows : nettoyage groupé", exception);
        }
        finally
        {
            if (gateHeld) _removalGate.Release();
            _batchCancellation = null;
            _removalRunning = false;
            await RefreshRemovalHistoryAsync();
            UpdateResidueSelection();
        }
    }

    private void BtnStopResidues_Click(object sender, RoutedEventArgs e)
    {
        _batchCancellation?.Cancel();
        BtnStopResidues.IsEnabled = false;
        TxtResidueBatchResult.Text = "Arrêt demandé ; la clé en cours sera terminée avant l'arrêt.";
    }

    internal static async Task<ResidueBatchResult> ExecuteResidueBatchAsync(
        IReadOnlyList<SoftwareResidueFinding> selected,
        Func<SoftwareResidueFinding, Task> remove,
        CancellationToken cancellationToken)
    {
        int removed = 0;
        foreach (SoftwareResidueFinding finding in selected)
        {
            // Cancellation is checked between transactions, never during backup or rollback.
            if (cancellationToken.IsCancellationRequested)
                return new(removed, 0, selected.Count - removed, true, null);
            try { await remove(finding); }
            catch (Exception exception)
            {
                return new(removed, 1, selected.Count - removed - 1, false, exception.Message);
            }
            removed++;
        }
        return new(removed, 0, 0, false, null);
    }

    internal sealed record ResidueBatchResult(int Removed, int Failed, int Remaining, bool Cancelled, string? Error);
}
