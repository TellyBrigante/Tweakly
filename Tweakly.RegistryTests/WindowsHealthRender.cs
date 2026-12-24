using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Optimisation_Tool.Helpers;
using Optimisation_Tool.WindowsHealth;

/// <summary>Rendu hors écran du bilan dans les deux thèmes. « --real » utilise le bilan réel du PC (lecture seule).</summary>
internal static class WindowsHealthRender
{
    internal static int Run(string[] args)
    {
        string output = args.SkipWhile(arg => arg != "--output").Skip(1).FirstOrDefault() ?? Path.GetTempPath();
        double width = double.Parse(args.SkipWhile(arg => arg != "--width").Skip(1).FirstOrDefault() ?? "950");
        HealthReport report = args.Contains("--real")
            ? HealthScanner.ScanAsync().GetAwaiter().GetResult().With(HealthScanner.ReadUpdatesAsync().GetAwaiter().GetResult())
            : Sample();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Optimisation_Tool.App();
                app.InitializeComponent();
                foreach (ThemeManager.Mode mode in new[] { ThemeManager.Mode.Dark, ThemeManager.Mode.Light })
                {
                    ThemeManager.Apply(mode);
                    var panel = new HealthPanel { Margin = new Thickness(16) };
                    panel.Show(report);
                    var root = new Border { Width = width, Child = panel };
                    root.SetResourceReference(Border.BackgroundProperty, "ThBg");
                    Arrange(root, width);
                    // Déplie tous les groupes, comme le ferait l'utilisateur.
                    for (int i = 0; i < 6; i++)
                    {
                        var groups = (StackPanel)panel.FindName("Groups");
                        Button? closed = groups.Children.OfType<Button>().FirstOrDefault(button =>
                            System.Windows.Automation.AutomationProperties.GetName(button).EndsWith("replié"));
                        if (closed == null || !args.Contains("--expand")) break;
                        closed.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Arrange(root, width);
                    }
                    Save(root, Path.Combine(output, $"health-{mode}.png"));

                    var scanning = new HealthPanel { Margin = new Thickness(16) };
                    scanning.ShowSample(new ScanProgress(14, 22, new[] { "fichiers système", "carte graphique", "fichiers temporaires" },
                        new[] { HealthArea.Stability, HealthArea.Junk }));
                    var scanningRoot = new Border { Width = width, Child = scanning };
                    scanningRoot.SetResourceReference(Border.BackgroundProperty, "ThBg");
                    Arrange(scanningRoot, width);
                    Save(scanningRoot, Path.Combine(output, $"scan-{mode}.png"));

                    var home = new Optimisation_Tool.Pages.PageAccueil(new Optimisation_Tool.MainWindow());
                    ((HealthPanel)home.FindName("WindowsHealth")).Show(report);
                    var window = new Border { Width = width, Height = 780, Child = home };
                    window.SetResourceReference(Border.BackgroundProperty, "ThBg");
                    window.Measure(new Size(width, 780));
                    window.Arrange(new Rect(0, 0, width, 780));
                    window.UpdateLayout();
                    Save(window, Path.Combine(output, $"home-{mode}.png"));
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Console.WriteLine(failure?.ToString() ?? "Windows health visual render: OK");
        return failure == null ? 0 : 1;
    }

    private static HealthReport Sample()
    {
        static HealthFix Fix(string target, FixKind kind, bool recommended = true) => new(target, recommended, kind, () => new HealthFixResult(true, ""));
        var crash = new BlueScreen(new DateTime(2026, 12, 3, 0, 13, 0), 0x133);
        return new HealthReport
        {
            BootTime = "30 s", StartupPrograms = 10,
            Unavailable = new[] { new MissedCheck(HealthArea.Protection, "pare-feu") },
            Findings = StabilityChecks.BlueScreens(new[] { crash with { When = crash.When.AddDays(17) }, crash }, new[] { new GraphicsFault(crash.When.AddHours(-6)) })
                .Select(item => item with { Area = HealthArea.Stability }).Concat(new[]
            {
                new HealthFinding("b", HealthLevel.Advice, "Firefox se lance avec Windows", "Navigateur : il s'ouvre aussi vite quand tu en as besoin.")
                    { Area = HealthArea.Startup, Measure = "74 s de processeur", HowTo = "Ne plus le lancer tout seul. Il reste installé et s'ouvre normalement. Réactivable ici à tout moment.", Fix = Fix("Firefox", FixKind.Startup) },
                new HealthFinding("j", HealthLevel.Advice, "Fichiers temporaires", "Laissés par des logiciels depuis plus de deux jours.")
                    { Area = HealthArea.Junk, Measure = "2,1 Go", ReclaimableBytes = 2254857830, HowTo = "Suppression définitive. Les fichiers encore utilisés restent en place.", Fix = Fix("Fichiers temporaires", FixKind.Delete) },
                new HealthFinding("c", HealthLevel.Optional, "Discord se lance avec Windows", "Utile seulement si tu veux recevoir les messages.")
                    { Area = HealthArea.Startup, HowTo = "Ne plus le lancer tout seul.", Fix = Fix("Discord", FixKind.Startup, false) },
                new HealthFinding("disk-space", HealthLevel.Ok, "Espace disque", "") { Area = HealthArea.Disk, Figure = "412 Go libres" },
            }).ToArray(),
        }.With(new UpdateReading(new WindowsUpdateStatus(new[] { "KB5072033", "KB5071959" }, 0, 0)));
    }

    private static void Arrange(FrameworkElement root, double width)
    {
        root.Measure(new Size(width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
        root.UpdateLayout();
    }

    private static void Save(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
