using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace OtterMonitor.App;

internal partial class CommandPalette : UserControl, IDisposable
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly Settings settings;
    private readonly string directory;
    private readonly Func<bool> save;
    private readonly Func<Task<IReadOnlyList<ChatTarget>>> catalog;
    private readonly Func<ChatTarget, ServiceAction, Task<ServiceChatAction>> execute;
    private readonly Action collapse;
    private readonly bool preview;
    private readonly Func<List<string>, bool> changeRoots;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<ServiceChatMessage> conversation;
    private bool busy;
    private bool guideOpen;
    private int workspaceRevision;
    private CancellationTokenSource? matching;
    internal Task WorkspaceReady { get; private set; } = Task.CompletedTask;
    internal int ProposalCount => Proposals.Children.Count;
    internal FrameworkElement DragHeader => ChatHeader;

    internal CommandPalette(Settings settings, string directory, Func<bool> save, Func<Task<IReadOnlyList<ChatTarget>>> catalog,
        Func<ChatTarget, ServiceAction, Task<ServiceChatAction>> execute, Action collapse, bool preview, Func<List<string>, bool>? changeRoots = null)
    {
        this.settings = settings; this.directory = directory; this.save = save; this.catalog = catalog;
        this.execute = execute; this.collapse = collapse; this.preview = preview;
        this.changeRoots = changeRoots ?? (roots =>
        {
            var previous = settings.ProjectRoots;
            settings.ProjectRoots = roots;
            if (save()) return true;
            settings.ProjectRoots = previous;
            return false;
        });
        conversation = settings.ServiceChatHistory;
        InitializeComponent();
        UpdateModel();
        foreach (var message in conversation) RenderMessage(message);
        guideOpen = settings.ProjectRoots is not { Count: > 0 };
        RenderFolders();
        UpdatePanels();
        Loaded += (_, _) => { FocusInput(); WorkspaceReady = RefreshWorkspaceAsync(); };
    }

    internal void FocusInput() { if (guideOpen) AddFolder.Focus(); else Input.Focus(); }
    private void Folders_Click(object sender, RoutedEventArgs e) => ShowFolders();
    internal void ShowFolders()
    {
        guideOpen = true;
        RenderFolders();
        UpdatePanels();
        WorkspaceReady = RefreshWorkspaceAsync();
        FocusInput();
    }

    internal void FoldersChanged()
    {
        matching?.Cancel();
        workspaceRevision++;
        if (settings.ProjectRoots is not { Count: > 0 }) guideOpen = true;
        ClearProposals();
        RenderFolders();
        UpdatePanels();
        WorkspaceReady = RefreshWorkspaceAsync();
    }

    internal bool ApplyFolders(IEnumerable<string> roots)
    {
        var revision = workspaceRevision;
        if (!changeRoots(ServiceChatScope.NormalizeRoots(roots))) return false;
        if (revision == workspaceRevision) FoldersChanged();
        return true;
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = UiText.T("Välj dina projektmappar"), Multiselect = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!ApplyFolders((settings.ProjectRoots ?? []).Concat(picker.FolderNames)))
            FolderStatus.Text = UiText.T("Projektmapparna kunde inte sparas.");
    }

    private void ContinueFolders_Click(object sender, RoutedEventArgs e)
    {
        if (settings.ProjectRoots is not { Count: > 0 }) return;
        guideOpen = false;
        UpdatePanels();
        FocusInput();
    }

    private void UpdatePanels()
    {
        FolderGuide.Visibility = guideOpen ? Visibility.Visible : Visibility.Collapsed;
        ConversationScroll.Visibility = guideOpen ? Visibility.Collapsed : Visibility.Visible;
        Composer.Visibility = guideOpen ? Visibility.Collapsed : Visibility.Visible;
        Welcome.Visibility = conversation.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderFolders()
    {
        FolderList.Children.Clear();
        var roots = settings.ProjectRoots ?? [];
        foreach (var root in roots)
        {
            var row = new DockPanel { Margin = new(0,0,0,8) };
            var remove = new Button { Content = "\uE711", FontFamily = new("Segoe Fluent Icons"), FontSize = 9,
                Style = (Style)FindResource("QuietButton"), Padding = new(7), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !busy };
            remove.ToolTip = UiText.F("Ta bort projektmappen {0}", root);
            AutomationProperties.SetName(remove, remove.ToolTip?.ToString() ?? "");
            remove.Click += (_, _) => ApplyFolders(roots.Where(folder => !folder.Equals(root, StringComparison.OrdinalIgnoreCase)));
            DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
            var text = new StackPanel { Margin = new(0,0,6,0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = Path.GetFileName(root) is { Length: > 0 } name ? name : root,
                FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = root, FontSize = 10, Foreground = Brush("MutedBrush"), Margin = new(0,3,0,0),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = root });
            row.Children.Add(text);
            FolderList.Children.Add(new Border { Child = row, BorderBrush = Brush("LineBrush"), BorderThickness = new(0,0,0,1), Margin = new(0,0,0,10) });
        }
        AddFolder.Content = UiText.T(roots.Count == 0 ? "Välj projektmapp…" : "+ Lägg till mapp");
        AddFolder.Style = (Style)FindResource(roots.Count == 0 ? "PrimaryButton" : "QuietButton");
        ContinueFolders.Visibility = roots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FolderStatus.Text = "";
    }

    private async Task RefreshWorkspaceAsync()
    {
        var revision = ++workspaceRevision;
        if (settings.ProjectRoots is not { Count: > 0 })
        {
            Placeholder.Text = UiText.T("Vad vill du göra?");
            return;
        }
        FolderStatus.Text = UiText.T("Letar efter dina projekt…");
        try
        {
            var targets = await catalog();
            if (lifetime.IsCancellationRequested || revision != workspaceRevision) return;
            var projects = targets.Where(target => target.Container is null).ToArray();
            var example = projects.OrderByDescending(target => target.Service.Preferred).FirstOrDefault();
            Placeholder.Text = example is null ? UiText.T("Vad vill du göra?") : UiText.F("Starta {0}…", example.Service.Name);
            FolderStatus.Text = projects.Length switch
            {
                0 => UiText.T("Inga tjänster hittades ännu. Du kan lägga till en annan mapp."),
                1 => UiText.T("En tjänst hittades i dina mappar."),
                var count => UiText.F("{0} tjänster hittades i dina mappar.", count)
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (revision == workspaceRevision && !lifetime.IsCancellationRequested)
                FolderStatus.Text = UiText.T("Det gick inte att läsa projektmapparna.");
        }
    }
    private void Collapse_Click(object sender, RoutedEventArgs e) => collapse();
    private void Input_Changed(object sender, TextChangedEventArgs e)
    {
        if (Placeholder is not null) Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void Send_Click(object sender, RoutedEventArgs e) => await SubmitAsync();
    private async void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift) return;
        e.Handled = true;
        await SubmitAsync();
    }

    internal async Task SubmitAsync(string? text = null)
    {
        var request = (text ?? Input.Text).Trim();
        if (settings.ProjectRoots is not { Count: > 0 }) { ShowFolders(); return; }
        if (busy || request.Length == 0) return;
        using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        matching = requestStop;
        Input.Clear(); ClearProposals(); Welcome.Visibility = Visibility.Collapsed;
        AddMessage(new(request, true));
        SetBusy(true);
        SetStatus(UiText.T("Tänker…"));
        try
        {
            var targets = await catalog();
            var services = targets.Select(target => target.Service).ToArray();
            IReadOnlyList<ServicePlan> plans;
            var key = new CommandModelKey(directory, settings.ServiceChatModel);
            if (!preview && key.Exists)
                plans = await new ServiceInterpreter(Http).InterpretAsync(request, services, conversation.ToArray(), settings.ServiceChatModel, key.Read()!, requestStop.Token);
            else plans = ServiceChat.LocalPlans(request, services);
            requestStop.Token.ThrowIfCancellationRequested();
            SetStatus(null);
            if (plans.Count == 0)
            {
                AddMessage(new(UiText.T("Vilka tjänster menar du? Beskriv gärna lite mer."), false));
                if (!preview && !key.Exists) SetStatus(UiText.F("Anslut {0} med din egen API-nyckel.", settings.ServiceChatModel == ServiceModel.Jev ? "JEV" : "GPT-6 Luna"));
            }
            else ShowPlans(plans.Take(2), targets);
        }
        catch (OperationCanceledException) when (requestStop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or CryptographicException or InvalidOperationException or OperationCanceledException or KeyNotFoundException)
        {
            SetStatus(UiText.T("Kunde inte tolka förfrågan. Kontrollera modellanslutningen eller försök igen."));
        }
        finally { matching = null; if (!lifetime.IsCancellationRequested) { SetBusy(false); FocusInput(); ConversationScroll.ScrollToEnd(); } }
    }

    private void ShowPlans(IEnumerable<ServicePlan> plans, IReadOnlyList<ChatTarget> targets)
    {
        var choices = plans.ToArray();
        if (choices.Length == 0) { ProposalSummary.Visibility = Visibility.Collapsed; return; }
        ProposalSummary.Text = choices.Length > 1 ? UiText.T("Välj ett förslag") : choices[0].Changes.Count > 1
            ? UiText.F("{0} tjänster i förslaget", choices[0].Changes.Count) : UiText.T("Förslag");
        ProposalSummary.Visibility = Visibility.Visible;
        foreach (var plan in choices)
        {
            var rows = new StackPanel();
            foreach (var change in plan.Changes)
            {
                var target = targets.First(item => item.Service.Id == change.Service.Id);
                AddRowDivider(rows);
                rows.Children.Add(ActionRow(new(change.Service.Name, change.Action, MainWindow.ChatCommand(target, change.Action),
                    change.Service.Ports, "", Location: change.Service.Location) { ServiceIcon = target.ServiceIcon },
                    async () => await ExecuteChangesAsync([change], plan, targets)));
            }
            var label = BatchCaption(plan);
            var approve = new Button { Content = ActionContent(plan.Changes[0].Action, label, Brush("AccentBrush"), plan.Changes.Select(change => change.Action).Distinct().Count() > 1 ? "ActionCheckGlyph" : null), Tag = "approve-plan",
                Style = (Style)FindResource("PrimaryButton"), Padding = new(11,7,11,7),
                FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0,9,0,1) };
            AutomationProperties.SetName(approve, label);
            approve.Click += async (_, _) => await ExecuteChangesAsync(plan.Changes, plan, targets);
            if (plan.Changes.Count > 1) rows.Children.Add(approve);
            Proposals.Children.Add(ActionCard(rows));
        }
    }

    private async Task ExecuteChangesAsync(IReadOnlyList<ServiceChange> selected, ServicePlan plan, IReadOnlyList<ChatTarget> targets)
    {
        if (busy || preview) return;
        SetBusy(true);
        SetStatus(UiText.T("Utför…"));
        Proposals.IsEnabled = false;
        try
        {
            var results = new List<ServiceChatAction>();
            foreach (var change in selected)
            {
                var target = targets.First(target => target.Service.Id == change.Service.Id);
                results.Add((await execute(target, change.Action)) with { ServiceIcon = target.ServiceIcon });
            }
            AddMessage(new(UiText.T("Utfört"), false, results));
            ClearProposals();
            var remaining = plan.Changes.Except(selected).ToArray();
            if (remaining.Length > 0) ShowPlans([new(remaining)], targets);
            SetStatus(null);
        }
        finally { SetBusy(false); Proposals.IsEnabled = true; FocusInput(); ConversationScroll.ScrollToEnd(); }
    }

    private void AddMessage(ServiceChatMessage message)
    {
        conversation.Add(message);
        if (conversation.Count > 30) conversation.RemoveRange(0, conversation.Count - 30);
        if (!preview) save();
        RenderMessage(message);
        ConversationScroll.ScrollToEnd();
    }

    private void RenderMessage(ServiceChatMessage message)
    {
        if (message.Actions is { } actions)
        {
            if (actions.Count == 0) return;
            var rows = new StackPanel();
            foreach (var action in actions) { AddRowDivider(rows); rows.Children.Add(ActionRow(action)); }
            Messages.Children.Add(ActionCard(rows));
            return;
        }
        var text = new TextBlock { Text = message.Text, FontSize = 11, TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
        Messages.Children.Add(new Border { Child = text, Background = message.FromUser ? Brush("CardBrush") : Brushes.Transparent,
            HorizontalAlignment = message.FromUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            CornerRadius = new(9,9,2,9), Padding = message.FromUser ? new(10,7,10,7) : new(0,3,0,3),
            MaxWidth = 294, Margin = new(message.FromUser ? 22 : 0,7,0,5) });
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Send.IsEnabled = ModelButton.IsEnabled = FoldersButton.IsEnabled = AddFolder.IsEnabled = !value;
        FolderList.IsEnabled = !value;
    }
    private void SetStatus(string? text) { StatusText.Text = text; StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible; }
    private Brush Brush(string name) => (Brush)FindResource(name);
    private void UpdateModel()
    {
        var provider = settings.ServiceChatModel == ServiceModel.Jev ? "JEV" : "GPT-6 Luna";
        var connected = !preview && new CommandModelKey(directory, settings.ServiceChatModel).Exists;
        var description = UiText.F("Modell och anslutning · {0} · {1}", provider, UiText.T(connected ? "Ansluten" : "Inte ansluten"));
        ModelButton.ToolTip = description;
        AutomationProperties.SetHelpText(ModelButton, description);
    }

    private void Model_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var window = new Window { Owner = owner, Title = UiText.T("Modell och anslutning"), Width = 390, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        _ = new WindowMaterial(window) { Appearance = settings.Appearance };
        var panel = new StackPanel { Margin = new(20) };
        var providers = new ComboBox { ItemsSource = new[] { "JEV", "GPT-6 Luna" }, SelectedIndex = settings.ServiceChatModel == ServiceModel.Jev ? 0 : 1, Margin = new(0,0,0,10) };
        panel.Children.Add(providers);
        var password = new PasswordBox { Padding = new(7), FontSize = 13, MaxLength = 500, Background = Brush("CardBrush"),
            Foreground = Brush("TextBrush"), CaretBrush = Brush("AccentBrush"), BorderBrush = Brush("LineBrush") };
        AutomationProperties.SetName(password, UiText.T("API-nyckel"));
        panel.Children.Add(new TextBlock { Text = UiText.T("API-nyckel"), Margin = new(0,0,0,5), FontSize = 11 });
        panel.Children.Add(password);
        panel.Children.Add(new TextBlock { Text = UiText.T("Modellen får din text, projektmetadata, Git-projektnamn och tjänsternas status. API-nyckeln krypteras på datorn."), TextWrapping = TextWrapping.Wrap, FontSize = 10.5, Foreground = Brush("MutedBrush"), Margin = new(0,9,0,10) });
        var status = new TextBlock { FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,10) }; panel.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        CommandModelKey SelectedKey() => new(directory, providers.SelectedIndex == 0 ? ServiceModel.Jev : ServiceModel.Luna);
        void UpdateStatus() { password.Clear(); status.Text = SelectedKey().Exists ? UiText.T("Ansluten") : UiText.T("Ange din API-nyckel för att ansluta."); }
        providers.SelectionChanged += (_, _) => UpdateStatus(); UpdateStatus();
        var disconnect = new Button { Content = UiText.T("Koppla från"), Style = (Style)FindResource("QuietButton"), Margin = new(0,0,8,0) };
        disconnect.Click += (_, _) => { try { SelectedKey().Clear(); UpdateStatus(); } catch (IOException) { status.Text = UiText.T("Kunde inte spara anslutningen."); } };
        var connect = new Button { Content = UiText.T("Spara"), Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        connect.Click += (_, _) =>
        {
            try
            {
                var value = password.Password.Trim();
                if (value.Length > 0) SelectedKey().Save(value);
                var previous = settings.ServiceChatModel;
                settings.ServiceChatModel = providers.SelectedIndex == 0 ? ServiceModel.Jev : ServiceModel.Luna;
                if (!save()) { settings.ServiceChatModel = previous; return; }
                password.Clear(); UpdateModel(); window.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { status.Text = UiText.T("Kunde inte spara anslutningen."); }
        };
        actions.Children.Add(disconnect); actions.Children.Add(connect); panel.Children.Add(actions); window.Content = panel;
        window.ShowDialog();
    }

    internal void LoadExample()
    {
        guideOpen = false;
        UpdatePanels();
        Messages.Children.Clear(); ClearProposals(); Welcome.Visibility = Visibility.Collapsed;
        RenderMessage(new(UiText.T("Starta TELLS och starta om Aurora"), true));
        var tells = new ChatService(1,"TELLS","LAAS","tells","nuxt",[],"pnpm run dev",":3000 " + UiText.T("(förväntad)"),false,false,[ServiceAction.Start]);
        var aurora = new ChatService(2,"Aurora_astro","Aurora_astro","aurora","astro",[],"bun run dev",":4321",true,false,[ServiceAction.Restart]);
        ChatTarget[] targets = [new(tells,"",null,null,null,"tells") { ServiceIcon = "node" },new(aurora,"",null,null,null,"aurora") { ServiceIcon = "bun" }];
        ShowPlans([new([new(tells,ServiceAction.Start),new(aurora,ServiceAction.Restart)])], targets);
    }
    public void Dispose() => lifetime.Cancel();
}
