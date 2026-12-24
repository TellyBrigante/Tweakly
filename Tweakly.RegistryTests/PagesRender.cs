using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Optimisation_Tool.Helpers;
using Optimisation_Tool.Pages;

/// <summary>
/// Affiche chaque page dans une fenêtre placée hors de l'écran, la laisse lire l'état du PC, puis enregistre
/// une image de toute sa hauteur. Aucun bouton n'est actionné : rien n'est modifié.
/// </summary>
internal static class PagesRender
{
    internal static int Run(string[] args)
    {
        string Value(string name, string fallback) => args.SkipWhile(arg => arg != name).Skip(1).FirstOrDefault() ?? fallback;
        string output = Value("--output", Path.GetTempPath());
        double width = double.Parse(Value("--width", "950"));
        int seconds = int.Parse(Value("--seconds", "12"));
        string[] only = Value("--only", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var problems = new List<string>();

        var thread = new Thread(() =>
        {
            // Comme dans la vraie application : les retours de tâches reviennent sur le fil de l'interface.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var app = new Optimisation_Tool.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            app.DispatcherUnhandledException += (_, e) => { problems.Add("Exception : " + e.Exception); e.Handled = true; };
            ThemeManager.Apply(ThemeManager.Mode.Dark);
            var main = new Optimisation_Tool.MainWindow();
            var pages = new Dictionary<string, Func<UserControl>>
            {
                ["Accueil"] = () => new PageAccueil(main), ["EventLog"] = () => new PageEventLog(main),
                ["Diagnostic"] = () => new PageDiagnostic(main), ["Info"] = () => new PageSpecs(main),
                ["Benchmark"] = () => new PageBenchmark(main), ["Monitoring"] = () => new PageMonitoring(main),
                ["ReseauMon"] = () => new PageReseauMonitoring(main), ["GameSession"] = () => new PageGameSession(),
                ["Windows"] = () => new PageWindows(main), ["Battery"] = () => new PageBatteryCalibration(main),
                ["CPU"] = () => new PageCPU(main), ["Fans"] = () => new PageVentilation(main),
                ["Nvidia"] = () => new PageNvidia(main), ["NvidiaApp"] = () => NvidiaProfiles(main), ["GpuTuning"] = () => new PageGpuTuning(),
                ["Reseau"] = () => new PageReseau(main), ["Privacy"] = () => new PagePrivacy(main),
                ["Nettoyage"] = () => new PageNettoyage(main), ["Registry"] = () => new PageRegistryInspection(),
                ["Apps"] = () => new PageApps(main), ["Fresh"] = () => new PageFresh(main), ["Reglages"] = () => new PageReglages(main),
            };

            var open = new List<(string Name, Window Window)>();
            foreach ((string name, Func<UserControl> create) in pages.Where(page => only.Length == 0 || only.Contains(page.Key)))
            {
                try
                {
                    var window = new Window
                    {
                        Content = create(), Width = width, Height = 780, Left = -20000, Top = -20000, WindowStyle = WindowStyle.None,
                        ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    };
                    window.SetResourceReference(Control.BackgroundProperty, "ThBg");
                    window.Show();
                    open.Add((name, window));
                }
                catch (Exception ex) { problems.Add($"{name} : {ex}"); }
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                foreach (ThemeManager.Mode mode in new[] { ThemeManager.Mode.Dark, ThemeManager.Mode.Light })
                {
                    ThemeManager.Apply(mode);
                    await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    foreach ((string name, Window window) in open)
                        try { Save((FrameworkElement)window.Content, Path.Combine(output, $"{name}-{mode}.png"), width); }
                        catch (Exception ex) { problems.Add($"{name} ({mode}) : {ex.Message}"); }
                }
                app.Dispatcher.InvokeShutdown();
            };
            timer.Start();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        foreach (string problem in problems.Distinct()) Console.WriteLine(problem);
        Console.WriteLine($"Pages render: {problems.Count} problème(s)");
        Environment.Exit(problems.Count == 0 ? 0 : 1);
        return 0;
    }

    /// <summary>Page NVIDIA ouverte sur la liste des profils, un profil global choisi. Rien n'est appliqué.</summary>
    private static UserControl NvidiaProfiles(Optimisation_Tool.MainWindow main)
    {
        var page = new PageNvidia(main);
        page.Loaded += (_, _) => page.Dispatcher.BeginInvoke(() =>
        {
            page.BtnTabApp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            page.ComboProfils.SelectedItem = "Global_Profil_K.nip";
        }, DispatcherPriority.ApplicationIdle);
        return page;
    }

    private static void Save(FrameworkElement page, string path, double width)
    {
        // Le défilement est neutralisé le temps de l'image pour voir la page entière.
        double height = Math.Clamp(FullHeight(page), 780, 6000);
        page.Measure(new Size(width, height));
        page.Arrange(new Rect(0, 0, width, height));
        page.UpdateLayout();
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle((Brush)Application.Current.FindResource("ThBg"), null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(page) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private static double FullHeight(DependencyObject root)
    {
        double hidden = 0;
        void Visit(DependencyObject node)
        {
            if (node is ScrollViewer { ScrollableHeight: > 0 } viewer) hidden = Math.Max(hidden, viewer.ScrollableHeight);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Visit(VisualTreeHelper.GetChild(node, i));
        }
        Visit(root);
        return ((FrameworkElement)root).ActualHeight + hidden;
    }
}
