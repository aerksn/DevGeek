using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Animation;

namespace OtterMonitor.App;

public partial class MainWindow
{
    private CommandPalette? commandPalette;
    private readonly ServiceSuspension serviceSuspension = new();
    private Task<List<ProjectCandidate>>? chatProjects;
    private string? chatRoots;
    private DateTime chatProjectsRead;
    private double monitorWidth, monitorHeight, monitorLeft;
    private double monitorMinimumWidth = 300, chatOpenedHeight;
    private SizeToContent monitorSizing;
    private readonly HashSet<string> chatActions = [];

    private void ChatToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ChatHost.Visibility == Visibility.Visible) CloseChat();
        else OpenCommands();
    }

    private void OpenCommandsFromTray() { ShowFromTray(); OpenCommands(); }

    private void WarmChatProjects()
    {
        var roots = (settings.ProjectRoots ?? []).ToArray();
        var signature = string.Join('|', roots);
        if (chatProjects is not null && chatRoots == signature && DateTime.UtcNow - chatProjectsRead < TimeSpan.FromSeconds(30)) return;
        chatRoots = signature;
        chatProjectsRead = DateTime.UtcNow;
        chatProjects = Task.Run(() => ProjectScanner.Scan(roots, telemetryStop.Token), telemetryStop.Token);
    }

    private bool SetProjectRoots(List<string> roots)
    {
        var previous = settings.ProjectRoots;
        settings.ProjectRoots = ServiceChatScope.NormalizeRoots(roots);
        if (!Save()) { settings.ProjectRoots = previous; return false; }
        chatProjectsRead = DateTime.MinValue;
        WarmChatProjects();
        commandPalette?.FoldersChanged();
        return true;
    }

    private void ManageProjectFolders()
    {
        OpenCommands();
        commandPalette?.ShowFolders();
    }

    private void OpenCommands()
    {
        if (closed) return;
        if (ChatHost.Visibility == Visibility.Visible) { commandPalette?.FocusInput(); return; }
        WarmChatProjects();
        if (commandPalette is null)
        {
            commandPalette = new(settings, store.DirectoryPath, Save, ChatCatalogAsync, ExecuteServiceAsync, CloseChat, preview, SetProjectRoots);
            ChatHost.Child = commandPalette;
            AttachHeaderDrag(commandPalette.DragHeader);
        }
        monitorWidth = ActualWidth;
        monitorHeight = ActualHeight;
        monitorLeft = Left;
        monitorSizing = SizeToContent;
        SizeToContent = SizeToContent.Manual;
        MonitorColumn.Width = new(monitorWidth - 4, GridUnitType.Star);
        ChatDividerColumn.Width = new(6);
        ChatDivider.Visibility = Visibility.Visible;
        ChatColumn.Width = new(338, GridUnitType.Star);
        ChatColumn.MinWidth = 260;
        MaxHeight = double.PositiveInfinity;
        DenseScroll.MaxHeight = double.PositiveInfinity;
        Height = Math.Max(500, monitorHeight);
        chatOpenedHeight = Height;
        Width = monitorWidth + 344;
        MinWidth = monitorMinimumWidth + 266;
        if (Left >= 0 && Left + Width > SystemParameters.WorkArea.Right) Left = Math.Max(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Right - Width);
        ChatHost.Visibility = Visibility.Visible;
        ServiceListHeading.Visibility = Visibility.Visible;
        ChatToggle.Background = (System.Windows.Media.Brush)FindResource("CardBrush");
        UpdateServiceCount();
        SizeApiBalances();
        if (!preview) commandPalette.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        commandPalette.FocusInput();
    }

    private void CloseChat()
    {
        if (ChatHost.Visibility != Visibility.Visible) return;
        var heightChanged = Math.Abs(ActualHeight - chatOpenedHeight) > 1;
        var chosenHeight = heightChanged ? ActualHeight : monitorHeight;
        var chosenWidth = MonitorColumn.ActualWidth + 4;
        ChatHost.Visibility = Visibility.Collapsed;
        ServiceListHeading.Visibility = Visibility.Collapsed;
        ChatToggle.Background = System.Windows.Media.Brushes.Transparent;
        ChatDivider.Visibility = Visibility.Collapsed;
        ChatDividerColumn.Width = new(0);
        ChatColumn.MinWidth = 0;
        ChatColumn.Width = new(0);
        MonitorColumn.Width = new(1, GridUnitType.Star);
        MinWidth = monitorMinimumWidth;
        Width = Math.Max(chosenWidth, MinWidth);
        Height = chosenHeight;
        MaxHeight = double.PositiveInfinity;
        Left = monitorLeft;
        SizeToContent = heightChanged ? SizeToContent.Manual : monitorSizing;
        DenseScroll.MaxHeight = SizeToContent == SizeToContent.Manual ? double.PositiveInfinity : 302;
    }

    private async Task<IReadOnlyList<ChatTarget>> ChatCatalogAsync()
    {
        WarmChatProjects();
        var projects = await chatProjects!;
        var result = new List<ChatTarget>();
        var groups = groupCache.Values.ToList();
        foreach (var launch in QuickStarts.Where(launch => ServiceChatScope.Includes(launch.Directory, settings.ProjectRoots ?? [])))
        {
            var group = groups.FirstOrDefault(group => group.Launch == launch);
            var project = projects.FirstOrDefault(project => SameDirectory(project.Directory, launch.Directory));
            var script = project?.Commands.FirstOrDefault(script => script.Command == launch.Command);
            result.Add(Target(launch.Name, launch.Directory, launch.Command, project, script, launch, group, "launch|" + launch.Id));
        }
        foreach (var group in groups.Where(group => group.Launch is null && !group.IsDocker
            && ServiceChatScope.Includes(group.Entries[0].ProjectDirectory, settings.ProjectRoots ?? [])))
        {
            var entry = group.Entries[0];
            var project = projects.FirstOrDefault(project => SameDirectory(project.Directory, entry.ProjectDirectory));
            result.Add(Target(group.Name, entry.ProjectDirectory ?? "", entry.IsDocker ? "docker" : project?.Recommended.Command ?? UiText.T("Process") + " " + entry.Pid,
                project, project?.Recommended, null, group, group.Key));
        }
        foreach (var container in docker.Containers)
        {
            var group = groups.FirstOrDefault(group => group.IsDocker && group.Entries[0].ContainerId == container.Id
                && group.Entries[0].DockerEndpoint == container.Endpoint);
            result.Add(Target(container.Name, container.Directory ?? "", "docker", null, null, null, group,
                PortGroup.OwnerKey(container.ControlEntry), container));
        }
        foreach (var project in projects)
        foreach (var script in project.Commands.Where(script => script.Recommended ||
            CommandCatalog.Words(script.Label).Any(word => word is "dev" or "start" or "serve" or "watch" or "preview" or "run")))
        {
            if (result.Any(target => SameDirectory(target.Directory, project.Directory) && (target.Service.Running || target.Service.Command == script.Command))) continue;
            var name = project.Name + (script.Recommended ? "" : " · " + script.Label);
            result.Add(Target(name, project.Directory, script.Command, project, script, null, null, project.Directory + "|" + script.Command));
        }
        var unique = result.Where(target => target.Service.Actions.Length > 0)
            .DistinctBy(target => (target.Directory.ToUpperInvariant(), target.Service.Command, target.Service.Running || target.Container is not null ? target.Key : ""))
            .ToArray();
        var defaults = unique.GroupBy(target => target.Service.Package ?? target.Service.Name)
            .Select(group => group.OrderByDescending(target => target.Service.Running)
                .ThenBy(target => target.Script is { Recommended: false })
                .ThenBy(target => target.Service.Location.Length).First()).ToHashSet();
        return unique.Select((target, index) => target with { Service = target.Service with { Id = index + 1, Preferred = defaults.Contains(target) } }).ToArray();
    }

    private ChatTarget Target(string name, string directory, string command, ProjectCandidate? project, ProjectCommand? script,
        QuickStart? launch, PortGroup? group, string key, DockerContainer? container = null)
    {
        var running = container?.Running ?? (group is not null || launch?.IsRunning == true);
        var paused = container?.Paused ?? (serviceSuspension.IsPaused(key) || group?.Entries[0].ContainerHealth == "paused");
        var docker = container is not null || group?.Entries[0].IsDocker == true;
        var canManage = launch?.RecoveryError is null && launch?.IsBusy != true && group?.IsStopping != true && launch?.ConfirmDeployment != true
            && (group is null || group.CanStop);
        ServiceAction[] actions = !canManage ? [] : running
            ? [ServiceAction.Start, ServiceAction.Stop, .. launch is not null || docker || script is not null ? new[] { ServiceAction.Restart } : [],
                .. paused ? new[] { ServiceAction.Resume } : new[] { ServiceAction.Pause }]
            : [ServiceAction.Start];
        var ports = group?.InlinePorts ?? (container is { Running: true } ? UiText.T("Inga publicerade portar")
            : project is not null && script is not null ? ServiceChat.ExpectedPorts(project, script) : UiText.T("Port upptäcks vid start"));
        var aliases = settings.CommandAliases.Where(alias => SameDirectory(alias.Directory, directory)).Select(alias => alias.Name).ToArray();
        var service = new ChatService(0, name, Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)), project?.PackageName,
            project?.Framework, aliases, command, ports, running, paused, actions)
        {
            Location = ServiceChatScope.Includes(directory, settings.ProjectRoots ?? []) ? Path.GetRelativePath((settings.ProjectRoots ?? []).First(root => ServiceChatScope.Includes(directory, [root])), directory) : Path.GetFileName(directory),
            Context = project?.Context, ProjectKey = directory, Script = script?.Label
        };
        return new(service, directory, script, launch, group?.Entries[0] ?? container?.ControlEntry, key)
        {
            Container = container,
            ServiceIcon = container is not null ? "docker" : group?.ServiceIcon ?? project?.ServiceIcon ?? "tcp"
        };
    }

    private async Task<ServiceChatAction> ExecuteServiceAsync(ChatTarget target, ServiceAction action)
    {
        if (preview) return Result(UiText.T("Förhandsvisning"));
        if (!chatActions.Add(target.Key)) return Result(UiText.T("Tjänsten är upptagen."), false);
        try
        {
            if (!target.Service.Actions.Contains(action)) throw new InvalidOperationException(UiText.T("Åtgärden är inte tillgänglig."));
            if (target.Container is null && !ServiceChatScope.Includes(target.Directory, settings.ProjectRoots ?? []))
                throw new InvalidOperationException(UiText.T("Tjänsten ligger utanför dina valda projektmappar."));
            var launch = target.Launch;
            var entry = target.Entry;
            var group = entry is null ? null : groupCache.GetValueOrDefault(PortGroup.OwnerKey(entry));
            if (target.Container is { } container)
            {
                var current = docker.Containers.FirstOrDefault(item => item.Id == container.Id && item.Endpoint == container.Endpoint);
                if (current is null || current.Running != container.Running || current.Paused != container.Paused)
                    throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
            }
            else if (entry is not null && group is null) throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
            if (launch is not null && (!SameDirectory(launch.Directory, target.Directory) || launch.Command != target.Service.Command))
                throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
            if (launch?.IsBusy == true || group?.IsStopping == true) throw new InvalidOperationException(UiText.T("Tjänsten är upptagen."));
            if (target.RunId is { } run && launch?.Session?.Record.RunId != run)
                throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
            if (target.Script is not null && action is ServiceAction.Start or ServiceAction.Restart)
            {
                var current = ProjectScanner.Inspect(target.Directory, settings.ProjectRoots ?? []).SelectMany(project => project.Commands)
                    .FirstOrDefault(script => script.Command == target.Service.Command);
                if (current is null || current.ScriptFingerprint != target.Script.ScriptFingerprint)
                {
                    chatProjectsRead = DateTime.MinValue;
                    throw new InvalidOperationException(UiText.T("Scriptet har ändrats. Skicka din förfrågan igen."));
                }
            }
            if (launch is not null) launch.IsBusy = true;
            if (group is not null) group.IsStopping = true;
            try
            {
                if (action == ServiceAction.Start && target.Service.Paused) action = ServiceAction.Resume;
                switch (action)
                {
                    case ServiceAction.Start:
                        if (target.Container is { Running: false } && entry is not null) { await DockerService.StartAsync(entry); break; }
                        if (entry is not null || launch?.IsRunning == true) return Result(UiText.T("Körs redan"));
                        launch ??= QuickStarts.FirstOrDefault(item => SameDirectory(item.Directory, target.Directory) && item.Command == target.Service.Command);
                        if (launch?.IsRunning == true) return Result(UiText.T("Körs redan"));
                        if (launch is null)
                        {
                            launch = new() { Name = target.Service.Name, Directory = target.Directory, Command = target.Service.Command };
                            QuickStarts.Add(launch);
                            if (!Save()) { QuickStarts.Remove(launch); return Result(UiText.T("Kunde inte spara tjänsten."), false); }
                        }
                        if (launch.ConfirmDeployment) throw new InvalidOperationException(UiText.T("Välj en lokal utvecklingstjänst."));
                        launch.IsBusy = false;
                        if (!await StartQuickStartAsync(launch, chat: true)) return Result(UiText.T("Kunde inte starta tjänsten."), false);
                        break;
                    case ServiceAction.Stop:
                        if (entry?.IsDocker == true) await DockerService.StopAsync(entry);
                        else if (launch?.Session is { IsRunning: true } session) { serviceSuspension.Resume(target.Key); await session.StopAsync(); }
                        else if (entry is not null) { serviceSuspension.Resume(target.Key); await portService.StopAsync(entry); }
                        else throw new InvalidOperationException(UiText.T("Tjänsten körs inte längre."));
                        break;
                    case ServiceAction.Restart:
                        if (entry?.IsDocker == true) await DockerService.RestartAsync(entry);
                        else if (launch?.Session is { IsRunning: true }) { serviceSuspension.Resume(target.Key); await launches.RestartAsync(launch); }
                        else if (entry is not null && target.Script is not null)
                        {
                            launch = QuickStarts.FirstOrDefault(item => SameDirectory(item.Directory, target.Directory) && item.Command == target.Service.Command);
                            if (launch is null)
                            {
                                launch = new() { Name = target.Service.Name, Directory = target.Directory, Command = target.Service.Command };
                                QuickStarts.Add(launch);
                                if (!Save()) { QuickStarts.Remove(launch); return Result(UiText.T("Kunde inte spara tjänsten."), false); }
                            }
                            if (launch.IsRunning || launch.IsBusy || launch.ConfirmDeployment)
                                throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
                            LaunchSession.Validate(launch);
                            launch.IsBusy = true;
                            serviceSuspension.Resume(target.Key);
                            await portService.StopAsync(entry);
                            launch.IsBusy = false;
                            if (!await StartQuickStartAsync(launch, chat: true)) return Result(UiText.T("Kunde inte starta tjänsten."), false);
                        }
                        else throw new InvalidOperationException(UiText.T("Tjänsten körs inte längre."));
                        break;
                    case ServiceAction.Pause:
                        if (entry?.IsDocker == true) await DockerService.SetPausedAsync(entry, true);
                        else serviceSuspension.Pause(target.Key, launch?.Session, entry);
                        break;
                    case ServiceAction.Resume:
                        if (entry?.IsDocker == true) await DockerService.SetPausedAsync(entry, false);
                        else serviceSuspension.Resume(target.Key);
                        break;
                }
                if (launch is not null) launch.IsPaused = serviceSuspension.IsPaused(target.Key);
                if (group is not null) group.IsPaused = action == ServiceAction.Pause;
            }
            finally
            {
                if (launch is not null) { launch.IsBusy = false; launch.Refresh(); }
                if (group is not null) group.IsStopping = false;
                ApplyFilter();
            }
            _ = RefreshPortsAsync();
            if (entry?.IsDocker == true) { dockerChecked = DateTime.MinValue; _ = RefreshDockerAsync(); }
            return Result(UiText.T("Klart"));
        }
        catch (Exception ex) { return Result(ex.Message, false); }
        finally { chatActions.Remove(target.Key); }

        ServiceChatAction Result(string result, bool success = true) => new(target.Service.Name, action,
            ChatCommand(target, action), target.Service.Ports, result, success, target.Service.Location) { ServiceIcon = target.ServiceIcon };
    }

    internal static string ChatCommand(ChatTarget target, ServiceAction action) => target.Entry is { IsDocker: true, ContainerId: { } container }
        ? "docker " + (action switch { ServiceAction.Restart => "restart", ServiceAction.Pause => "pause", ServiceAction.Resume => "unpause", ServiceAction.Stop => "stop", _ => "start" }) + " " + container[..Math.Min(12, container.Length)]
        : target.Service.Command;

    private bool ConfirmDeployment(QuickStart entry) => Dialogs.Confirm(this, UiText.T("Bekräfta deploy"),
        entry.Name + "\n\n" + entry.Command + "\n" + entry.Directory, UiText.T("Deploya"));

    private void TrackCommandRuns()
    {
        foreach (var entry in QuickStarts) entry.IsPaused = serviceSuspension.IsPaused("launch|" + entry.Id);
        foreach (var group in groupCache.Values)
            group.IsPaused = group.Entries[0].ContainerHealth == "paused"
                || serviceSuspension.IsPaused(group.Launch is { } launch ? "launch|" + launch.Id : group.Key);
    }

    private static bool SameDirectory(string? left, string? right) => !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right)
        && string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    internal void LoadServiceChatExample() { OpenCommands(); commandPalette!.LoadExample(); }
    internal void LoadFolderGuidePreview() => ManageProjectFolders();

    private void UpdateServiceCount() => ServiceListCount.Text = UiText.F("{0} igång · {1} totalt",
        Ports.Count(port => !port.IsPaused) + LaunchRows.Count(launch => launch.IsRunning && !launch.IsPaused), Ports.Count + LaunchRows.Count);

    internal async Task<string> VerifyServiceMatchesAsync(IEnumerable<string> requests, ServiceModel model, bool includeDocker = true)
    {
        if (includeDocker) await RefreshDockerAsync();
        var targets = await ChatCatalogAsync();
        var key = new CommandModelKey(store.DirectoryPath, model).Read() ?? throw new InvalidOperationException("The selected model is not connected.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        var results = new List<object>();
        foreach (var request in requests)
        {
            Dictionary<string, string>? decisions = null;
            long? inputTokens = null;
            var plans = await new ServiceInterpreter(http, response =>
            {
                if (response.TryGetProperty("usage", out var usage) && usage.TryGetProperty("input_tokens", out var input) && input.TryGetInt64(out var tokens))
                    inputTokens = (inputTokens ?? 0) + tokens;
                if (response.TryGetProperty("answers", out var answers))
                    decisions = answers.EnumerateObject().ToDictionary(answer => answer.Name, answer =>
                    {
                        var choice = answer.Value.GetProperty("choice").ToString();
                        return targets.FirstOrDefault(target => "s" + target.Service.Id == choice)?.Service.Location ?? choice;
                    });
            }).InterpretAsync(request, targets.Select(target => target.Service).ToArray(), [], model, key, CancellationToken.None);
            results.Add(new { request, inputTokens, estimatedCostUsd = inputTokens * 0.042m / 1_000_000m, decisions, candidates = ServiceChat.Candidates(request, targets.Select(target => target.Service).ToArray()).Take(8)
                .Select(service => new { service.Id, service.Name, service.Folder, service.Location, service.Initials }),
                plans = plans.Select(plan => plan.Changes.Select(change => new
            {
                service = change.Service.Name, location = change.Service.Location, action = change.Action.ToString(), command = change.Service.Command
            })) });
        }
        return JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
    }
}

internal sealed record ChatTarget(ChatService Service, string Directory, ProjectCommand? Script, QuickStart? Launch, PortEntry? Entry, string Key)
{
    public string ServiceIcon { get; init; } = "tcp";
    public Guid? RunId { get; init; } = Launch?.Session?.Record.RunId;
    public DockerContainer? Container { get; init; }
}
