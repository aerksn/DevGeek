using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OtterMonitor.Core;

namespace OtterMonitor.App;

/// <summary>Short confirmations floating over the list, and the empty state.</summary>
public partial class MainWindow
{
    private DispatcherTimer? toastTimer;

    /// <summary>Shows a confirmation for a few seconds; problems stay a little longer and get a warning icon.</summary>
    private void SetStatus(string message, bool problem = false)
    {
        if (closed) return;
        ToastText.Text = message;
        ToastIcon.Text = problem ? "" : ""; // Warning or CheckMark
        ToastIcon.Foreground = (Brush)FindResource(problem ? "RoseBrush" : "AccentBrush");
        if (toastTimer is null)
        {
            toastTimer = new DispatcherTimer();
            toastTimer.Tick += (_, _) => { toastTimer.Stop(); FadeToast(0); };
        }
        toastTimer.Stop();
        toastTimer.Interval = TimeSpan.FromSeconds(problem ? 5 : 3);
        Toast.Visibility = Visibility.Visible;
        FadeToast(1);
        toastTimer.Start();
        // Screen readers hear the message without moving focus.
        (UIElementAutomationPeer.FromElement(ToastText) ?? UIElementAutomationPeer.CreatePeerForElement(ToastText))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void FadeToast(double to)
    {
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 120 : 260));
        if (to == 0) fade.Completed += (_, _) => { if (toastTimer?.IsEnabled != true) HideToast(); };
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    private void HideToast()
    {
        toastTimer?.Stop();
        Toast.BeginAnimation(OpacityProperty, null);
        Toast.Opacity = 0; Toast.Visibility = Visibility.Collapsed;
    }

    private void UpdateEmptyState(string query)
    {
        var empty = Ports.Count == 0 && LaunchRows.Count == 0;
        EmptyState.Visibility = empty && scanned && query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DenseEmptyPorts.Visibility = empty && (query.Length > 0 || !scanned) ? Visibility.Visible : Visibility.Collapsed;
        DenseEmptyPorts.Text = query.Length > 0 ? UiText.F("Inget matchar \u201D{0}\u201D", query) : UiText.T("Läser aktiva portar…");
        if (EmptyState.IsVisible || empty) EmptyHint.Text = groupCache.Count > 0 && developmentOnly
            ? UiText.F("{0} {1} p\u00E5 portar. Avmarkera Bara utveckling i \u2304-menyn f\u00F6r att se {2}.", groupCache.Count, (groupCache.Count == 1 ? UiText.T("annan process lyssnar") : UiText.T("andra processer lyssnar")), (groupCache.Count == 1 ? UiText.T("den") : UiText.T("dem")))
            : UiText.T("Starta en dev-server så dyker den upp här, eller lägg till en snabbstart.");
    }

    /// <summary>Preview: one failing and one warning service plus a visible confirmation, for screenshots.</summary>
    public void LoadStatusExample()
    {
        if (!preview) return;
        Ports.Single(group => group.Name == "demo-web").SetProbe(new(UiText.T("Svarar inte"), Core.ServiceTone.Bad, null, UiText.T("Förhandsvisning · Exempeldata"), DateTime.UtcNow));
        Ports.Single(group => group.Name == "dotnet").SetProbe(new("HTTP 404", Core.ServiceTone.Warning, 31, UiText.T("Förhandsvisning · Exempeldata"), DateTime.UtcNow));
        SetStatus(UiText.T("Kopierade http://localhost:3000/."));
        Toast.BeginAnimation(OpacityProperty, null); Toast.Opacity = 1; // Skip the fade so the still image shows it.
    }

    private void VerifyFeedback(Action<bool, string> check)
    {
        var copies = previewCopies = [];
        try
        {
            Copy("http://localhost:5173/", "Kopierade http://localhost:5173/."); UpdateLayout();
            var toastBottom = Toast.TranslatePoint(new Point(0, Toast.ActualHeight), DensePorts).Y;
            check(Toast.IsVisible && !Toast.IsHitTestVisible && ToastText.Text == "Kopierade http://localhost:5173/." && ToastIcon.Text == ""
                && toastBottom <= DensePorts.ActualHeight && toastBottom >= DensePorts.ActualHeight - 12 && Toast.ActualWidth < DensePorts.ActualWidth,
                "A copy confirmation floats at the bottom of the list without taking clicks");
            SetStatus("Urklippet var upptaget. Försök igen.", problem: true); UpdateLayout();
            check(ToastIcon.Text == "" && ToastIcon.Foreground == FindResource("RoseBrush") && toastTimer!.Interval == TimeSpan.FromSeconds(5),
                "A problem replaces the confirmation with a warning icon and stays longer");
            HideToast(); UpdateLayout();
            check(!Toast.IsVisible && toastTimer?.IsEnabled != true, "The confirmation can be dismissed");
        }
        finally { previewCopies = null; HideToast(); }

        var group = Ports.First(owner => !owner.IsDocker);
        var row = RowVisuals<Border>(DensePortList).Single(border => ReferenceEquals(border.DataContext, group) && border.ContextMenu is not null);
        var wash = RowVisuals<System.Windows.Shapes.Rectangle>(row).Single(rectangle => rectangle.Name == "ToneWash");
        var height = row.ActualHeight;
        group.SetProbe(new("HTTP 500", Core.ServiceTone.Bad, 20, "Preview only", DateTime.UtcNow)); UpdateLayout();
        check(wash.Fill is SolidColorBrush { Color.A: > 0 } && Math.Abs(wash.TranslatePoint(new Point(0, 0), row).X) <= 0.5 && row.ActualHeight == height
            && !RowVisuals<System.Windows.Shapes.Rectangle>(DensePortList).Any(rectangle => rectangle.Name == "ToneEdge"),
            "A failing service gets a faint tint across the row, without an edge or a change in row size");
        group.SetProbe(new("HTTP 404", Core.ServiceTone.Warning, 20, "Preview only", DateTime.UtcNow)); UpdateLayout();
        check(wash.Fill == Brushes.Transparent, "A warning keeps only its yellow status text");
        group.SetProbe(new("HTTP 200", Core.ServiceTone.Good, 20, "Preview only", DateTime.UtcNow)); UpdateLayout();
        check(wash.Fill == Brushes.Transparent, "A healthy service has no tint");

        var savedPorts = nativePorts; var savedDocker = docker; var savedLaunches = QuickStarts.ToList();
        try
        {
            nativePorts = []; docker = new([], 0, ""); QuickStarts.Clear(); ApplyFilter(); UpdateLayout();
            check(EmptyState.IsVisible && !DenseEmptyPorts.IsVisible && EmptyMascot.Source is not null && EmptyAdd.IsVisible && EmptyHint.Text.StartsWith("Starta en dev-server")
                && EmptyState.ActualHeight <= DenseScroll.MinHeight, "With nothing running, the empty state shows the otter, a hint and a new quick start button within three rows");
            nativePorts = [new(443, "127.0.0.1", 9999, "other-service", "TCP", null)]; ApplyFilter(); UpdateLayout();
            check(EmptyState.IsVisible && EmptyHint.Text.StartsWith("1 annan process"), "The empty state explains ports hidden by the development filter");
            OpenFilter("finns-inte"); UpdateLayout();
            check(!EmptyState.IsVisible && DenseEmptyPorts.IsVisible, "An empty search shows the search message instead of the empty state");
            CloseFilter();
        }
        finally { nativePorts = savedPorts; docker = savedDocker; foreach (var entry in savedLaunches) QuickStarts.Add(entry); ApplyFilter(); UpdateLayout(); }
        check(!EmptyState.IsVisible && !DenseEmptyPorts.IsVisible && Ports.Count == 5, "The empty state disappears as soon as services return");
    }

    /// <summary>"Ny snabbstart" with the project list, searching the saved folders or the usual code folders.</summary>
    public QuickStartDialog CreateNewQuickStartDialog(IReadOnlyList<string>? roots = null) =>
        new(null, roots ?? settings.ProjectRoots ?? [], QuickStarts.ToList(), SetProjectRoots) { Owner = this };

    private async Task VerifyQuickStartPicker(Action<bool, string> check)
    {
        var repos = Path.Combine(Path.GetTempPath(), "otter-monitor-picker-" + Guid.NewGuid().ToString("N"));
        void Write(string relative, string text) { var path = Path.Combine(repos, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Write(@"shop\package.json", """{ "name": "shop", "scripts": { "dev": "vite" } }""");
        Write(@"api\package.json", """{ "name": "api", "scripts": { "dev": "bun --watch .", "build": "bun build ." } }""");
        Write(@"api\bun.lock", "");
        Write(@"stack\compose.yaml", "services: {}");
        var shop = new QuickStart { Name = "Butiken", Directory = Path.Combine(repos, "shop"), Command = "npm run dev" };
        QuickStarts.Add(shop);
        var dialog = CreateNewQuickStartDialog([repos]);
        dialog.WindowStartupLocation = WindowStartupLocation.Manual; dialog.Left = -16000; dialog.Top = -16000; dialog.ShowActivated = true;
        try
        {
            dialog.Show();
            await dialog.Scan;
            await dialog.VerifyPicker(check);
        }
        finally { dialog.Close(); QuickStarts.Remove(shop); ApplyFilter(); Directory.Delete(repos, true); }
    }

    private async Task VerifyLogWindow(Action<bool, string> check)
    {
        var text = LogWindow.ExampleText.Replace("\r\n", "\n") + "\n";
        var window = LogWindow.ForText("demo-app", "bun run dev   ·   C:\\repos\\demo-app", () => text);
        window.Owner = this; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -16000; window.Top = -16000; window.ShowActivated = false;
        try { window.Show(); await window.VerifyLog(check, () => text, more => text += more); }
        finally { window.Close(); }
    }

    private async Task VerifyCommandPalette(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "otter-command-palette-" + Guid.NewGuid().ToString("N"));
        var laas = Path.Combine(root, "LAAS");
        var astro = Path.Combine(root, "Aurora_astro");
        Directory.CreateDirectory(laas);
        Directory.CreateDirectory(astro);
        File.WriteAllText(Path.Combine(laas, "package.json"), """{"name":"nuxt-app","packageManager":"pnpm@9.0.0","scripts":{"dev":"nuxt dev"}}""");
        File.WriteAllText(Path.Combine(astro, "package.json"), """{"name":"astro-project","scripts":{"dev":"astro dev","deploy:staging":"echo staging","deploy:prod":"echo production"}}""");
        var fixture = new Settings { ProjectRoots = [root], CommandAliases = [new("TELLS", laas)] };
        var services = new[]
        {
            new ChatService(1, "TELLS", "LAAS", "tells", "nuxt", [], "pnpm run dev", ":3000", false, false, [ServiceAction.Start]),
            new ChatService(2, "Aurora_astro", "Aurora_astro", "aurora", "astro", [], "bun run dev", ":4321", true, false, [ServiceAction.Restart, ServiceAction.Stop, ServiceAction.Pause])
        };
        var targets = services.Select(service => new ChatTarget(service, root, null, null, null, service.Name) { ServiceIcon = service.Id == 1 ? "node" : "bun" }).ToArray();
        var executed = new List<ServiceAction>();
        var panel = new CommandPalette(fixture, root, () => true, () => Task.FromResult<IReadOnlyList<ChatTarget>>(targets),
            (target, action) =>
            {
                executed.Add(action);
                return Task.FromResult(new ServiceChatAction(target.Service.Name, action, target.Service.Command, target.Service.Ports, UiText.T("Klart")));
            }, () => { }, preview: false);
        OpenCommands();
        UpdateLayout();
        VerifyChatHeaderDrag(commandPalette!.DragHeader, check);
        var original = ChatHost.Child;
        try
        {
            ChatHost.Child = panel;
            await panel.SubmitAsync("starta TELLS och starta om Aurora");
            UpdateLayout();
            check(ChatHost.IsVisible && Window.GetWindow(panel) == this && ActualWidth > monitorWidth,
                "The service chat is embedded on the right of the monitor in the same window");
            var chatWidth = ChatHost.ActualWidth;
            var width = Width;
            var requestedHeight = Math.Min(820, SystemParameters.WorkArea.Height);
            Width += 230; Height = requestedHeight; UpdateLayout();
            check(ChatHost.ActualWidth > chatWidth && Math.Abs(ServiceShell.ActualWidth - MonitorColumn.ActualWidth - ChatDividerColumn.ActualWidth - ChatColumn.ActualWidth) < 1,
                "Widening the window expands both panes without leaving unused horizontal space");
            var leftWidth = MonitorColumn.ActualWidth;
            ChatDivider.Focus();
            ChatDivider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(ChatDivider)!, 0, Key.Left) { RoutedEvent = Keyboard.KeyDownEvent });
            UpdateLayout();
            check(MonitorColumn.ActualWidth < leftWidth && ChatColumn.ActualWidth > chatWidth,
                "The actual splitter makes the service list narrower and the chat wider");
            ChatDivider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(ChatDivider)!, 0, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent });
            UpdateLayout();
            check(Math.Abs(MonitorColumn.ActualWidth - leftWidth) < 1, "The splitter can also give the space back to the service list");
            check(ActualHeight >= requestedHeight - 1 && double.IsPositiveInfinity(DenseScroll.MaxHeight) && DenseScroll.ViewportHeight > 302,
                $"The complete window and service list can grow to the available screen height ({ActualHeight:0}/{requestedHeight:0} px) beyond their former limits");
            UpdateAssistantRows(); UpdateLayout();
            check(double.IsPositiveInfinity(DenseScroll.MaxHeight)
                && Math.Abs(DenseScroll.TranslatePoint(new Point(0, DenseScroll.ActualHeight), this).Y - UsageSection.TranslatePoint(new Point(), this).Y) <= 1,
                "Refreshing assistant quotas keeps the chat's service viewport extended to the fixed footer");
            check(DenseScroll.TranslatePoint(new Point(), DensePorts).Y < 1,
                "The service list stays at the top of the monitor when the chat makes the window taller");
            Width = width; UpdateLayout();
            check(executed.Count == 0 && panel.ProposalCount == 1, "A multi-service proposal waits for approval before changing any service");
            var rowButtons = RowVisuals<Button>(panel).Where(button => button.Tag is ServiceChatAction).ToArray();
            check(rowButtons.Length == 2 && rowButtons.All(button => button.Content is StackPanel
                && RowVisuals<System.Windows.Shapes.Path>(button).Any() && RowVisuals<TextBlock>(button).Any(text => text.Text == ServiceChat.ActionLabel(((ServiceChatAction)button.Tag).Action))),
                "Proposal actions combine a clear action icon and a visible verb");
            check(RowVisuals<ContentControl>(panel).Where(control => Equals(control.Tag, "service-icon")).Count(control =>
                ReferenceEquals(control.ContentTemplate, FindResource("ServiceIconTemplate"))) == 2
                && rowButtons.Select(button => ((ServiceChatAction)button.Tag).ServiceIcon).SequenceEqual(["node", "bun"]),
                "Chat proposals reuse the original runtime icon template and preserve each service's runtime");
            var batchAction = RowVisuals<Button>(panel).Single(button => Equals(button.Tag, "approve-plan"));
            check(AutomationProperties.GetName(batchAction) == UiText.F("Utför {0} åtgärder", 2)
                && RowVisuals<TextBlock>(batchAction).Any(text => text.Text == UiText.F("Utför {0} åtgärder", 2)),
                "A mixed-action proposal labels its batch button with the number of actions being approved");
            RowVisuals<Button>(panel).Single(button => button.Tag is ServiceChatAction { Name: "TELLS" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(executed.SequenceEqual([ServiceAction.Start]) && panel.ProposalCount == 1,
                "The row action starts only the selected service and leaves the other requested service available");
            RowVisuals<Button>(panel).Single(button => button.Tag is ServiceChatAction { Name: "Aurora_astro" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(executed.SequenceEqual([ServiceAction.Start, ServiceAction.Restart]) && panel.ProposalCount == 0,
                "A second row action executes the remaining service without repeating the first");
            executed.Clear();
            await panel.SubmitAsync("starta TELLS och starta om Aurora");
            RowVisuals<Button>(panel).Single(button => Equals(button.Tag, "approve-plan")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(executed.SequenceEqual([ServiceAction.Start, ServiceAction.Restart]) && panel.ProposalCount == 0
                && fixture.ServiceChatHistory.Last().Actions?.Count == 2, "One approval executes both requested actions and records their results");
            check(fixture.ServiceChatHistory.Last().Actions!.Select(action => action.ServiceIcon).SequenceEqual(["node", "bun"]),
                "Execution history keeps runtime icons with the actual results");
            var normalChatWidth = ChatColumn.Width;
            var normalMonitorWidth = MonitorColumn.Width;
            var originalTarget = targets[0];
            var longName = new string('W', 72);
            targets[0] = originalTarget with { Service = originalTarget.Service with { Name = longName } };
            ChatColumn.Width = new(260); MonitorColumn.Width = new(1, GridUnitType.Star);
            await panel.SubmitAsync("starta " + longName);
            UpdateLayout();
            var title = RowVisuals<TextBlock>(panel).Single(text => text.Text == longName);
            var actionButton = RowVisuals<Button>(panel).Single(button => button.Tag is ServiceChatAction);
            check(title.ActualHeight > 20 && title.TranslatePoint(new Point(title.ActualWidth, 0), panel).X <= actionButton.TranslatePoint(new Point(), panel).X
                && RowVisuals<TextBlock>(panel).Where(text => Equals(text.Tag, "service-ports") || Equals(text.Tag, "service-command"))
                    .All(text => text.TranslatePoint(new Point(text.ActualWidth, 0), panel).X <= panel.ActualWidth),
                "Long service names wrap at the minimum chat width while commands, ports and actions stay inside the pane");
            targets[0] = originalTarget; ChatColumn.Width = normalChatWidth; MonitorColumn.Width = normalMonitorWidth;
            panel.LoadExample();
            UpdateLayout();
            var input = (TextBox)panel.FindName("Input");
            var placeholder = (TextBlock)panel.FindName("Placeholder");
            input.Clear(); input.Focus(); UpdateLayout();
            var placeholderCenter = placeholder.TranslatePoint(new Point(0, placeholder.ActualHeight / 2), panel).Y;
            var caret = input.GetRectFromCharacterIndex(0, true);
            var caretCenter = input.TranslatePoint(new Point(0, caret.Y + caret.Height / 2), panel).Y;
            check(!caret.IsEmpty && Math.Abs(caretCenter - placeholderCenter) <= 1.5,
                "The empty input caret and project placeholder share the same vertical center");
            input.Text = "A"; UpdateLayout();
            var typedCaret = input.GetRectFromCharacterIndex(0, true);
            check(Math.Abs(input.TranslatePoint(new Point(0, typedCaret.Y + typedCaret.Height / 2), panel).Y - placeholderCenter) <= 1.5,
                "Typing the first character keeps the text on the placeholder's line");
            input.Text = "alpha\nbeta"; UpdateLayout();
            check(input.GetRectFromCharacterIndex(6).Y > input.GetRectFromCharacterIndex(0).Y + 8 && input.ActualHeight <= input.MaxHeight,
                "The aligned input still supports several lines without exceeding its height limit");
            input.Clear(); UpdateLayout();
            var modelButton = (Button)panel.FindName("ModelButton");
            check(modelButton.Content is System.Windows.Shapes.Path && !RowVisuals<System.Windows.Shapes.Ellipse>(modelButton).Any()
                && modelButton.ToolTip?.ToString()?.Contains("JEV", StringComparison.Ordinal) == true,
                "Model settings use an accessible icon with provider information in the tooltip and no green dot");
            check(panel.ProposalCount == 1 && RowVisuals<TextBlock>(panel).Any(text => text.Text == ":4321"),
                "One proposal contains multiple services with explicit actions, commands and ports");
            await panel.SubmitAsync("starta något helt okänt");
            check(panel.ProposalCount == 0, "Unclear requests ask for more detail without opening a service list");
            await VerifyChatScope(check);
            await VerifyFolderGuide(check, root);
        }
        finally
        {
            panel.Dispose(); ChatHost.Child = original; CloseChat();
            ConfigureCompactWindow();
            Directory.Delete(root, recursive: true);
        }
    }

    private async Task VerifyChatScope(Action<bool, string> check)
    {
        var saved = (docker, groupCache, chatProjects, chatRoots, chatProjectsRead, QuickStarts.ToList());
        var savedRoots = settings.ProjectRoots;
        try
        {
            settings.ProjectRoots = [@"C:\repos"];
            chatProjects = Task.FromResult(new List<ProjectCandidate>());
            chatRoots = string.Join('|', settings.ProjectRoots);
            chatProjectsRead = DateTime.UtcNow;
            QuickStarts.Clear();
            QuickStarts.Add(new() { Name = "inside-repos", Directory = @"C:\repos\inside", Command = "npm run dev" });
            QuickStarts.Add(new() { Name = "outside-repos", Directory = @"D:\other", Command = "npm run dev" });
            var groups = PortGroup.Create([
                new(4321, "127.0.0.1", 98761, "node", "node", DateTime.UtcNow, ProjectName: "native-inside", ProjectDirectory: @"C:\repos\native"),
                new(4322, "127.0.0.1", 98762, "node", "node", DateTime.UtcNow, ProjectName: "native-outside", ProjectDirectory: @"D:\other")
            ]);
            groupCache = groups.ToDictionary(group => group.Key);
            var container = new DockerContainer("aaaaaaaaaaaaaaaa", "docker-no-ports", "npipe://./pipe/docker_engine", true, false, @"D:\other", []);
            docker = new([], 1, "test") { Containers = [container] };
            var targets = await ChatCatalogAsync();
            check(targets.Select(target => target.Service.Name).Order().SequenceEqual(new[] { "docker-no-ports", "inside-repos", "native-inside" }),
                "The actual chat catalog includes only selected project folders and local Docker containers, including those without ports");
            docker = docker with { Containers = [container, container with { Id = "bbbbbbbbbbbbbbbb", Name = "new-container", Running = false }] };
            targets = await ChatCatalogAsync();
            check(targets.Single(target => target.Service.Name == "new-container").Service.Actions.SequenceEqual([ServiceAction.Start]),
                "A newly discovered stopped container appears in the next chat request with a start action");
        }
        finally
        {
            (docker, groupCache, chatProjects, chatRoots, chatProjectsRead) = (saved.docker, saved.groupCache, saved.chatProjects, saved.chatRoots, saved.chatProjectsRead);
            settings.ProjectRoots = savedRoots;
            QuickStarts.Clear();
            foreach (var launch in saved.Item6) QuickStarts.Add(launch);
            ApplyFilter();
        }
    }

    private async Task VerifyFolderGuide(Action<bool, string> check, string root)
    {
        var fixture = new Settings();
        var scans = 0;
        var allowSave = true;
        Task<IReadOnlyList<ChatTarget>> Catalog()
        {
            scans++;
            var targets = (fixture.ProjectRoots ?? []).Select((folder, index) =>
            {
                var name = Path.GetFileName(folder);
                var service = new ChatService(index + 1, name, name, name, "nuxt", [], "npm run dev", ":3000", false, false, [ServiceAction.Start]);
                return new ChatTarget(service, folder, null, null, null, folder);
            }).ToArray();
            return Task.FromResult<IReadOnlyList<ChatTarget>>(targets);
        }
        var panel = new CommandPalette(fixture, root, () => allowSave, Catalog,
            (_, _) => throw new InvalidOperationException("The folder guide must never start a service."), () => { }, preview: true);
        var original = ChatHost.Child;
        try
        {
            ChatHost.Child = panel;
            await panel.WorkspaceReady;
            UpdateLayout();
            var guide = (FrameworkElement)panel.FindName("FolderGuide");
            var composer = (FrameworkElement)panel.FindName("Composer");
            var prompt = (TextBlock)panel.FindName("Placeholder");
            check(guide.IsVisible && !composer.IsVisible && scans == 0,
                "The empty chat opens the folder guide and scans no folders before the user chooses access");
            var atlas = Path.Combine(root, "Atlas");
            var beacon = Path.Combine(root, "Beacon");
            check(panel.ApplyFolders([atlas, beacon, atlas]), "The folder guide saves a selection of several project folders");
            await panel.WorkspaceReady;
            UpdateLayout();
            check(fixture.ProjectRoots?.Count == 2 && ((Panel)panel.FindName("FolderList")).Children.Count == 2,
                "The guide shows every selected folder and deduplicates repeated selections");
            RowVisuals<Button>(panel).Single(button => Equals(button.Content, UiText.T("Fortsätt till chatten"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            check(composer.IsVisible && !guide.IsVisible && prompt.Text.Contains("Atlas"),
                "After setup the input example uses a project from the user's selected folders");
            panel.ShowFolders();
            check(panel.ApplyFolders([beacon]), "Folders can be changed after startup");
            await panel.WorkspaceReady;
            check(prompt.Text.Contains("Beacon") && !prompt.Text.Contains("Atlas"), "Changing folders refreshes the personal input example");
            allowSave = false;
            check(!panel.ApplyFolders([atlas]) && fixture.ProjectRoots!.SequenceEqual([beacon]),
                "A failed folder save preserves the previously selected access");
            allowSave = true;
            var previousScans = scans;
            panel.ApplyFolders([]);
            await panel.WorkspaceReady;
            UpdateLayout();
            check(guide.IsVisible && !composer.IsVisible && scans == previousScans, "Removing the last folder returns to setup without an implicit disk scan");
            panel.LoadExample(); UpdateLayout();
            RowVisuals<Button>(panel).First(button => button.Tag is ServiceChatAction).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(fixture.ServiceChatHistory.Count == 0 && panel.ProposalCount == 1,
                "Preview action buttons show the real design while never starting a service or writing history");
        }
        finally { panel.Dispose(); ChatHost.Child = original; }
    }

    /// <summary>The application icon at the closest size that is at least <paramref name="size"/> pixels.</summary>
    internal static BitmapSource IconFrame(int size)
    {
        var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/otter-monitor.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return decoder.Frames.OrderBy(frame => frame.PixelWidth >= size ? frame.PixelWidth : 10_000 - frame.PixelWidth).First();
    }
}
