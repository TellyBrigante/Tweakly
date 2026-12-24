using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>
    /// Bilan de Windows en haut de l'accueil. L'analyse ne modifie rien ; seules les lignes cochées sont
    /// corrigées, après une confirmation qui les liste.
    /// </summary>
    public partial class HealthPanel : UserControl
    {
        private readonly UndoJournal _journal = new();
        private readonly Dictionary<string, bool> _choices = new();   // coché ou décoché par l'utilisateur
        private readonly HashSet<string> _expanded = new() { HealthGroups.Automatic, HealthGroups.Manual };
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly Stopwatch _elapsed = new();
        private Task<UpdateReading>? _updates;
        private HealthReport? _report;
        private bool _busy;

        /// <summary>Ouvre une page de Tweakly à partir de son étiquette de navigation.</summary>
        public Action<string>? Navigate { get; set; }
        public Action<string>? Log { get; set; }

        public HealthPanel()
        {
            InitializeComponent();
            _clock.Tick += (_, _) => ShowElapsed();
            HealthTiles.Fill(Tiles, HealthAreas.All.Select(area => new AreaSummary(area, AreaState.Unknown, "—")), this);
        }

        /// <summary>Premier bilan de la session ; les suivants sont demandés par l'utilisateur.</summary>
        public Task StartFirstScanAsync() => _report == null ? ScanAsync(keepUpdates: false) : Task.CompletedTask;

        private async void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            ResultBox.Visibility = Visibility.Collapsed;
            await ScanAsync(keepUpdates: false);
        }

        private async Task ScanAsync(bool keepUpdates)
        {
            if (_busy) return;
            if (!keepUpdates || _updates == null) _updates = HealthScanner.ReadUpdatesAsync();
            Task<UpdateReading> updates = _updates;
            HealthReport report;
            SetBusy("Analyse de Windows en cours", "Lecture seule : rien n'est modifié.");
            try
            {
                report = await HealthScanner.ScanAsync(new Progress<ScanProgress>(ShowProgress));
                if (updates.IsCompleted) report = report.With(await updates);
                Show(report);
                Log?.Invoke($"État de Windows : analyse terminée en {HealthText.Seconds(_elapsed.Elapsed.TotalSeconds)}. {TxtHeadline.Text.Replace("État de Windows : ", "")}.");
                AppLog.Write("État de Windows : contrôles les plus longs : " + string.Join(", ",
                    report.Durations.Take(4).Select(check => $"{check.Name} {HealthText.Seconds(check.Seconds)}")));
            }
            catch (Exception ex)
            {
                AppLog.Error("État de Windows : analyse", ex);
                TxtHeadline.Text = "État de Windows : analyse impossible";
                TxtStatus.Text = ex.Message;
                HealthTiles.Fill(Tiles, HealthAreas.All.Select(area => new AreaSummary(area, AreaState.Unknown, "—")), this);
                return;
            }
            finally { SetIdle(); }

            // Windows Update répond parfois bien après : le reste du bilan est déjà utilisable.
            if (report.Updates != UpdateReading.Pending) return;
            UpdateReading reading = await updates;
            if (ReferenceEquals(_report, report) && !_busy) Show(report.With(reading));
        }

        private async void BtnFix_Click(object sender, RoutedEventArgs e)
        {
            List<HealthFinding> selection = Selection();
            if (_busy || selection.Count == 0 || !HealthConfirmation.Ask(selection)) return;

            SetBusy("Correction en cours", "Laisse Tweakly ouvert jusqu'à la fin.");
            List<HealthFixResult> results;
            try
            {
                results = await Task.Run(() => HealthFixer.Apply(selection, _journal,
                    step => Dispatcher.BeginInvoke(() => ShowProgress(step))));
            }
            finally { SetIdle(); }

            await ShowResultsAsync(results, selection.Any(item => item.Fix!.Kind == FixKind.Startup));
        }

        private async Task RestoreAsync(UndoEntry entry)
        {
            if (_busy) return;
            SetBusy("Réactivation en cours", entry.Label);
            HealthFixResult result;
            try { result = await Task.Run(() => HealthFixer.Restore(entry, _journal)); }
            finally { SetIdle(); }
            Log?.Invoke($"État de Windows : {result.Message}.");
            await ShowResultsAsync(new[] { result }, startupChanged: true);
        }

        private async Task ShowResultsAsync(IReadOnlyList<HealthFixResult> results, bool startupChanged)
        {
            HealthRows.FillResults(ResultList, results, startupChanged, this);
            ResultBox.Visibility = Visibility.Visible;
            // Nouvelle lecture complète : l'affichage reflète l'état réel, pas ce qui était demandé.
            await ScanAsync(keepUpdates: true);
        }

        internal void Show(HealthReport report)
        {
            _report = report;
            int problems = report.CriticalCount + report.AdviceCount;
            Led.SetResourceReference(Border.BackgroundProperty,
                report.CriticalCount > 0 ? "ThCrit" : problems > 0 ? "ThWarn" : report.Unavailable.Count > 0 ? "ThTextDim" : "ThOk");
            TxtHeadline.Text = problems > 0
                ? $"État de Windows : {HealthText.Plural(problems, "point à corriger", "points à corriger")}"
                : report.Unavailable.Count > 0 ? "État de Windows : bilan incomplet" : "État de Windows : tout est en ordre";
            TxtStatus.Text = $"Analysé à {report.CheckedAt:HH:mm}. Rien n'est modifié sans ton accord.";
            HealthTiles.Fill(Tiles, HealthAreas.Summarize(report), this);

            TxtUnavailable.Text = "Non vérifié : " + string.Join(", ", report.Unavailable.Select(check => check.Name)) + ".";
            TxtUnavailable.Visibility = report.Unavailable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RebuildGroups();
        }

        private void RebuildGroups()
        {
            Groups.Children.Clear();
            if (_report == null) return;
            foreach (HealthGroup group in HealthGroups.Build(_report, ReadUndo()))
            {
                bool open = _expanded.Contains(group.Title);
                Groups.Children.Add(HealthRows.Header(group, open, this, () =>
                {
                    if (!_expanded.Remove(group.Title)) _expanded.Add(group.Title);
                    RebuildGroups();
                }));
                if (!open) continue;

                foreach (HealthFinding finding in group.Findings)
                    Groups.Children.Add(HealthRows.Finding(finding, IsSelected(finding), this,
                        selected => { _choices[finding.Id] = selected; UpdateFixButton(); },
                        () => HealthLauncher.Open(finding.OpenTarget, Navigate, Log)));
                foreach (UndoEntry entry in group.Undo)
                    Groups.Children.Add(HealthRows.Undo(entry, this, () => _ = RestoreAsync(entry)));
            }
            UpdateFixButton();
        }

        private IReadOnlyList<UndoEntry> ReadUndo()
        {
            try { return _journal.Read(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                AppLog.ErrorOnce("health-undo-read", "État de Windows : journal d'annulation inaccessible", ex);
                return Array.Empty<UndoEntry>();
            }
        }

        private bool IsSelected(HealthFinding finding)
            => finding.Fix != null && _choices.GetValueOrDefault(finding.Id, finding.Fix.Recommended);

        private List<HealthFinding> Selection()
            => _report?.Findings.Where(IsSelected).ToList() ?? new List<HealthFinding>();

        private void UpdateFixButton()
        {
            int count = Selection().Count;
            BtnFix.Content = count > 0 ? $"Corriger ({count})" : "Corriger";
            BtnFix.IsEnabled = !_busy && count > 0;
        }

        // ── Avancement ───────────────────────────────────────────────────────

        private void ShowProgress(ScanProgress progress)
        {
            if (!_busy) return;   // dernier message arrivé après la fin
            Bar.Maximum = progress.Total;
            Bar.Value = progress.Done;
            TxtProgress.Text = progress.Describe();
            HealthTiles.Fill(Tiles, HealthAreas.WhileScanning(_report, progress.PendingAreas), this);
        }

        private void ShowProgress(FixProgress step)
        {
            if (step.Result != null) Log?.Invoke($"État de Windows : {step.Result.Message}.");
            if (!_busy) return;
            Bar.Maximum = step.Total;
            Bar.Value = step.Result == null ? step.Index - 1 : step.Index;
            TxtProgress.Text = $"Action {step.Index} sur {step.Total} : {step.Target}";
        }

        /// <summary>État « en cours » figé, pour les rendus de contrôle.</summary>
        internal void ShowSample(ScanProgress progress)
        {
            SetBusy("Analyse de Windows en cours", "Lecture seule : rien n'est modifié.");
            _clock.Stop();
            ShowProgress(progress);
        }

        private void ShowElapsed() => TxtElapsed.Text = $"{(int)_elapsed.Elapsed.TotalSeconds} s";

        private void SetBusy(string title, string status)
        {
            _busy = true;
            BtnScan.IsEnabled = BtnFix.IsEnabled = Groups.IsEnabled = false;
            TxtHeadline.Text = title;
            TxtStatus.Text = status;
            TxtProgress.Text = "";
            Bar.Value = 0;
            ProgressBox.Visibility = Visibility.Visible;
            _elapsed.Restart();
            ShowElapsed();
            _clock.Start();
        }

        private void SetIdle()
        {
            _busy = false;
            _clock.Stop();
            _elapsed.Stop();
            ProgressBox.Visibility = Visibility.Collapsed;
            BtnScan.IsEnabled = Groups.IsEnabled = true;
            UpdateFixButton();
        }
    }
}
