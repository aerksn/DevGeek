using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OtterMonitor.Core;

namespace OtterMonitor.App;

public partial class App : Application
{
    private Mutex? instance;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--verify-service-chat"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var reportIndex = Array.IndexOf(e.Args, "--report");
            var requestsIndex = Array.IndexOf(e.Args, "--requests");
            if (reportIndex < 0 || requestsIndex < 0 || reportIndex + 1 >= e.Args.Length || requestsIndex + 1 >= e.Args.Length) { Shutdown(2); return; }
            try
            {
                var matchStore = new SettingsStore(DataDirectory.Default);
                var matchSettings = matchStore.Load();
                var rootIndex = Array.IndexOf(e.Args, "--project-root");
                if (rootIndex >= 0 && rootIndex + 1 < e.Args.Length) matchSettings.ProjectRoots = ServiceChatScope.NormalizeRoots([e.Args[rootIndex + 1]]);
                var matchWindow = new MainWindow(matchStore, matchSettings, preview: true);
                var requests = File.ReadAllLines(e.Args[requestsIndex + 1]).Where(text => !string.IsNullOrWhiteSpace(text));
                var model = e.Args.Contains("--luna") ? ServiceModel.Luna : ServiceModel.Jev;
                File.WriteAllText(e.Args[reportIndex + 1], await matchWindow.VerifyServiceMatchesAsync(requests, model, includeDocker: !e.Args.Contains("--projects-only")));
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(e.Args[reportIndex + 1], ex.Message); Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--read-anthropic-balance") || e.Args.Contains("--read-openai-balance") || e.Args.Contains("--read-jev-balance"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var rootIndex = Array.IndexOf(e.Args, "--data-root"); var reportIndex = Array.IndexOf(e.Args, "--report");
            if (rootIndex < 0 || reportIndex < 0 || rootIndex + 1 >= e.Args.Length || reportIndex + 1 >= e.Args.Length) { Shutdown(2); return; }
            try
            {
                var result = await BillingBrowser.ReadBalanceAsync(e.Args[rootIndex + 1], jev: e.Args.Contains("--read-jev-balance"), anthropic: e.Args.Contains("--read-anthropic-balance"));
                File.WriteAllText(e.Args[reportIndex + 1], System.Text.Json.JsonSerializer.Serialize(result.Message, BalanceStore.JsonOptions));
                if (result.Diagnostic is not null) File.WriteAllText(e.Args[reportIndex + 1] + ".diagnostic.json", result.Diagnostic);
                Shutdown(result.Message.State == "ok" ? 0 : 1);
            }
            catch (Exception ex) { File.WriteAllText(e.Args[reportIndex + 1], ex.GetType().Name); Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--verify-claude-browser"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var reportIndex = Array.IndexOf(e.Args, "--report");
            var rootIndex = Array.IndexOf(e.Args, "--test-root");
            var phaseIndex = Array.IndexOf(e.Args, "--session-phase");
            if (reportIndex < 0 || rootIndex < 0 || reportIndex + 1 >= e.Args.Length || rootIndex + 1 >= e.Args.Length) { Shutdown(1); return; }
            try { File.WriteAllText(e.Args[reportIndex + 1], await ClaudeUsageBrowser.VerifyAsync(e.Args[rootIndex + 1], phaseIndex >= 0 && phaseIndex + 1 < e.Args.Length ? e.Args[phaseIndex + 1] : "reader")); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(e.Args[reportIndex + 1], ex.ToString()); Shutdown(1); }
            return;
        }
        if (e.Args.Length == 1 && e.Args[0] is "--install-claude-usage" or "--remove-claude-usage")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var bridge = new ClaudeUsageInstaller(DataDirectory.Resolve(DataDirectory.Default, DataDirectory.Legacy, ClaudeUsageInstaller.DefaultSettingsFile), ClaudeUsageInstaller.DefaultSettingsFile, DataDirectory.Legacy);
                if (e.Args[0] == "--install-claude-usage") bridge.Install(); else bridge.Uninstall();
                Shutdown(0);
            }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--verify-billing-session"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var reportIndex = Array.IndexOf(e.Args, "--report");
            var rootIndex = Array.IndexOf(e.Args, "--test-root");
            var phaseIndex = Array.IndexOf(e.Args, "--session-phase");
            if (reportIndex < 0 || rootIndex < 0 || phaseIndex < 0 || reportIndex + 1 >= e.Args.Length || rootIndex + 1 >= e.Args.Length || phaseIndex + 1 >= e.Args.Length) { Shutdown(1); return; }
            try { File.WriteAllText(e.Args[reportIndex + 1], await BillingBrowser.VerifySessionAsync(e.Args[rootIndex + 1], e.Args[phaseIndex + 1], e.Args.Contains("--baseline"))); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(e.Args[reportIndex + 1], ex.ToString()); Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--verify-background") || e.Args.Contains("--verify-jev-background") || e.Args.Contains("--verify-anthropic-background"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var reportIndex = Array.IndexOf(e.Args, "--report");
            var rootIndex = Array.IndexOf(e.Args, "--test-root");
            if (reportIndex < 0 || rootIndex < 0 || reportIndex + 1 >= e.Args.Length || rootIndex + 1 >= e.Args.Length) { Shutdown(1); return; }
            try { File.WriteAllText(e.Args[reportIndex + 1], e.Args.Contains("--verify-anthropic-background") ? await BillingBrowser.VerifyAnthropicAsync(e.Args[rootIndex + 1]) : e.Args.Contains("--verify-jev-background") ? await BillingBrowser.VerifyJevAsync(e.Args[rootIndex + 1]) : await BillingBrowser.VerifyAsync(e.Args[rootIndex + 1])); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(e.Args[reportIndex + 1], ex.ToString()); Shutdown(1); }
            return;
        }
        // Retired browser invocations must not open a regular desktop window.
        if (e.Args.FirstOrDefault()?.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) == true)
        {
            Shutdown(1); return;
        }
        if (e.Args.Length == 1 && e.Args[0] == "--exit")
        {
            // Used by the installer and uninstaller: ask a running Otter Monitor to quit and wait until its exe is free.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(RequestExit() ? 0 : 1); return;
        }
        if (e.Args.Length == 3 && e.Args[0] == "--keep-launch")
        {
            try { Shutdown(LaunchSession.HoldJob(e.Args[1], e.Args[2])); }
            catch { Shutdown(1); }
            return;
        }
        var preview = e.Args.Contains("--preview");
        var capture = e.Args.Contains("--capture-live");
        if ((preview || capture) && !e.Args.Contains("--stay-open"))
        {
            // Headless preview failures must report an error instead of leaving an invisible dialog open.
            DispatcherUnhandledException += (_, error) =>
            {
                var reportIndex = Array.IndexOf(e.Args, "--report");
                var outputIndex = Array.IndexOf(e.Args, "--output");
                var errorPath = reportIndex >= 0 && reportIndex + 1 < e.Args.Length ? e.Args[reportIndex + 1]
                    : outputIndex >= 0 && outputIndex + 1 < e.Args.Length ? Path.ChangeExtension(e.Args[outputIndex + 1], ".error.txt") : null;
                if (errorPath is not null) File.WriteAllText(errorPath, error.Exception.ToString());
                error.Handled = true; Shutdown(1);
            };
        }
        if (!preview && !capture)
        {
            instance = new Mutex(true, "Local\\OtterMonitor.Desktop", out var first);
            if (!first)
            {
                // The first instance may be hidden in the notification area; ask it to show itself.
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out var existing)) using (existing) existing.Set();
                else MessageBox.Show(UiText.T("Otter Monitor körs redan. Du hittar ikonen i systemfältet."), "Otter Monitor");
                Shutdown(); return;
            }
            showRequests = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            exitRequests = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        }
        // Only the single real instance moves the PortPilot-era folder; previews never touch user data.
        var store = new SettingsStore(preview || capture ? DataDirectory.Default : DataDirectory.Resolve(DataDirectory.Default, DataDirectory.Legacy, ClaudeUsageInstaller.DefaultSettingsFile));
        Settings settings;
        try { settings = preview || capture ? new Settings() : store.Load(); }
        catch (Exception ex)
        {
            MessageBox.Show(UiText.F("Inst\u00E4llningarna kunde inte l\u00E4sas. Filen har inte \u00E4ndrats.\n\n{0}\n\n{1}", store.FilePath, ex.Message), "Otter Monitor", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1); return;
        }
        if (preview || capture) settings.Language = e.Args.Contains("--swedish") ? "sv" : "en";
        UiText.SetLanguage(settings.Language);
        var main = new MainWindow(store, settings, preview || capture);
        MainWindow = main;
        if (preview || capture)
        {
            var stayOpen = e.Args.Contains("--stay-open");
            if (stayOpen)
            {
                main.Title = UiText.T("Otter Monitor · Designförhandsvisning");
                main.EnableGlassPreview(); // Interactive previews use real glass, without reading or saving user data.
            }
            else
            {
                main.WindowStartupLocation = WindowStartupLocation.Manual;
                main.Left = -16000; main.Top = -16000; main.ShowInTaskbar = false; main.ShowActivated = false;
            }
            if (preview) main.LoadPreview(e.Args.Contains("--empty"));
            if (preview && e.Args.Contains("--theme-example")) main.LoadThemePreview();
            if (preview && e.Args.Contains("--group-example")) main.LoadGroupExamplePreview();
            if (preview && e.Args.Contains("--status-example")) main.LoadStatusExample();
            main.Show();
            if (capture) await main.RefreshAllForCaptureAsync();
            var materialIndex = Array.IndexOf(e.Args, "--material-report");
            if (materialIndex >= 0 && materialIndex + 1 < e.Args.Length) File.WriteAllText(e.Args[materialIndex + 1], main.DescribeMaterial());
            if (e.Args.Contains("--verify-ui"))
            {
                var reportIndex = Array.IndexOf(e.Args, "--report");
                var report = await main.VerifyPreviewControlsAsync();
                if (reportIndex >= 0 && reportIndex + 1 < e.Args.Length) File.WriteAllText(e.Args[reportIndex + 1], report);
            }
            Window renderedWindow = main;
            if (e.Args.Contains("--chat-example")) main.LoadServiceChatExample();
            if (e.Args.Contains("--folder-guide")) main.LoadFolderGuidePreview();
            if (e.Args.Contains("--log-example"))
            {
                var log = LogWindow.ForText("Auroraidentity-Land", @"bun run dev   ·   C:\repos\aurora\auroraidentity_land", () => LogWindow.ExampleText);
                log.Owner = main; log.WindowStartupLocation = WindowStartupLocation.Manual; log.Left = -16000; log.Top = -16000; log.ShowInTaskbar = false; log.ShowActivated = false;
                log.Show(); await log.Refresh();
                renderedWindow = log;
            }
            if (e.Args.Contains("--new-dialog"))
            {
                // The project picker as it looks on this computer: searches the usual code folders, read-only.
                var picker = main.CreateNewQuickStartDialog(ProjectScanner.DefaultRoots());
                picker.WindowStartupLocation = WindowStartupLocation.Manual; picker.Left = -16000; picker.Top = -16000; picker.ShowInTaskbar = false; picker.ShowActivated = false;
                picker.Show(); await picker.Scan;
                if (e.Args.Contains("--select-first")) picker.SelectFirstProject();
                renderedWindow = picker;
            }
            if (e.Args.Contains("--dialog"))
            {
                renderedWindow = new QuickStartDialog(new QuickStart { Name = UiText.T("Starta dev miljö"), Directory = @"C:\repos\demo-app", Command = "bun run dev" }) { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
                renderedWindow.Show();
            }
            if (e.Args.Contains("--balance-dialog") || e.Args.Contains("--jev-balance-dialog") || e.Args.Contains("--anthropic-balance-dialog"))
            {
                renderedWindow = e.Args.Contains("--anthropic-balance-dialog") ? main.CreateAnthropicBalanceDialog() : e.Args.Contains("--jev-balance-dialog") ? main.CreateJevBalanceDialog() : main.CreateBalanceDialog();
                renderedWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                renderedWindow.Left = -16000; renderedWindow.Top = -16000;
                renderedWindow.ShowActivated = false;
                renderedWindow.Show();
            }
            if (e.Args.Contains("--settings-dialog"))
            {
                renderedWindow = main.CreateSettingsWindow();
                if (e.Args.Contains("--settings-general")) ((SettingsWindow)renderedWindow).SelectSection("general");
                if (e.Args.Contains("--settings-appearance")) ((SettingsWindow)renderedWindow).SelectSection("appearance");
                renderedWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                renderedWindow.Left = -16000; renderedWindow.Top = -16000; renderedWindow.ShowActivated = false;
                renderedWindow.Show();
            }
            if (e.Args.Contains("--menu-preview")) renderedWindow = main.OpenMenuPreview();
            if (e.Args.Contains("--appearance-dialog"))
            {
                renderedWindow = main.CreateAppearanceDialog();
                renderedWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                renderedWindow.Left = -16000; renderedWindow.Top = -16000; renderedWindow.ShowActivated = false;
                renderedWindow.Show();
            }
            if (materialIndex >= 0 && materialIndex + 1 < e.Args.Length && renderedWindow != main)
            {
                var description = renderedWindow switch { AppearanceDialog colors => colors.DescribeMaterial(), SettingsWindow options => options.DescribeMaterial(), _ => null };
                if (description is not null) File.AppendAllText(e.Args[materialIndex + 1], "\n\nDialog:\n" + description);
            }
            if (stayOpen)
            {
                if (renderedWindow != main)
                {
                    renderedWindow.Left = main.Left + (main.ActualWidth - renderedWindow.ActualWidth) / 2;
                    renderedWindow.Top = main.Top;
                    renderedWindow.ShowInTaskbar = true;
                    renderedWindow.Activate();
                }
                return;
            }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            renderedWindow.UpdateLayout();
            var pathIndex = Array.IndexOf(e.Args, "--output");
            var path = pathIndex >= 0 && pathIndex + 1 < e.Args.Length ? e.Args[pathIndex + 1] : Path.Combine(Environment.CurrentDirectory, "otter-monitor-preview.png");
            var visual = renderedWindow;
            // RenderTargetBitmap cannot capture the compositor's desktop blur. Static previews show the solid fallback.
            visual.Background = (Brush)FindResource("BackgroundBrush");
            var bitmap = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
            main.Close(); Shutdown(); return;
        }
        // Started at sign-in: go straight to the notification area.
        if (e.Args.Contains("--tray")) main.StartInTray();
        main.Show();
        if (showRequests is not null)
            showWait = ThreadPool.RegisterWaitForSingleObject(showRequests, (_, _) => main.Dispatcher.BeginInvoke(main.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        if (exitRequests is not null)
            exitWait = ThreadPool.RegisterWaitForSingleObject(exitRequests, (_, _) => main.Dispatcher.BeginInvoke(() => main.ExitApplication(quiet: true)), null, Timeout.Infinite, executeOnlyOnce: true);
    }
    private const string ShowEventName = "Local\\OtterMonitor.Desktop.Show", ExitEventName = "Local\\OtterMonitor.Desktop.Exit";
    private EventWaitHandle? showRequests, exitRequests;
    private RegisteredWaitHandle? showWait, exitWait;

    private static bool RequestExit()
    {
        if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var exit)) return true; // Not running.
        var running = System.Diagnostics.Process.GetProcessesByName("OtterMonitor").Where(process => process.Id != Environment.ProcessId).ToList();
        using (exit) exit.Set();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var exited = running.All(process => { using (process) return process.WaitForExit(Math.Max(0, (int)(deadline - DateTime.UtcNow).TotalMilliseconds)); });
        return exited;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        showWait?.Unregister(null); exitWait?.Unregister(null); showRequests?.Dispose(); exitRequests?.Dispose();
        try { instance?.ReleaseMutex(); } catch (ApplicationException) { /* Not owned: a second instance or a tool mode. */ }
        instance?.Dispose(); base.OnExit(e);
    }
}
