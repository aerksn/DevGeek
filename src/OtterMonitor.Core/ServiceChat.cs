using System.Text.RegularExpressions;

namespace OtterMonitor.Core;

public enum ServiceAction { Start, Restart, Pause, Stop, Resume }
public enum ServiceModel { Jev, Luna }

public sealed record ChatService(int Id, string Name, string Folder, string? Package, string? Framework, string[] Aliases,
    string Command, string Ports, bool Running, bool Paused, ServiceAction[] Actions)
{
    public string Location { get; init; } = Folder;
    public bool Preferred { get; init; }
    public ProjectContext? Context { get; init; }
    // Used locally to share metadata without conflating copies under different selected roots.
    public string? ProjectKey { get; init; }
    public string? Script { get; init; }
    public string[] Initials => ServiceChat.Acronyms(this).Distinct().ToArray();
    public string SearchText => string.Join(' ', new[] { Name, Folder, Package, Framework, Ports, Location, Context?.GitName, Context?.ConfigTitle }.Concat(Aliases));
}

public sealed record ServiceChange(ChatService Service, ServiceAction Action);
public sealed record ServicePlan(IReadOnlyList<ServiceChange> Changes);
public sealed record ServiceChatAction(string Name, ServiceAction Action, string Command, string Ports, string Result, bool Succeeded = true, string? Location = null)
{
    public string ServiceIcon { get; init; } = "tcp";
}
public sealed record ServiceChatMessage(string Text, bool FromUser, List<ServiceChatAction>? Actions = null);

public static class ServiceChat
{
    public static IReadOnlyList<ChatService> Candidates(string request, IReadOnlyList<ChatService> services)
    {
        var terms = SearchWords(request);
        var all = services.OrderByDescending(service => terms.Count(term => SearchWords(service.SearchText)
                .Any(word => word.StartsWith(term, StringComparison.OrdinalIgnoreCase)) || service.Initials.Contains(term)))
            .ThenByDescending(service => service.Running).ThenByDescending(service => service.Preferred)
            .ThenBy(service => service.Location.Length).ToArray();
        return all;
    }

    public static string ActionLabel(ServiceAction action) => UiText.T(action switch
    {
        ServiceAction.Restart => "Starta om",
        ServiceAction.Pause => "Pausa",
        ServiceAction.Stop => "Stoppa",
        ServiceAction.Resume => "Återuppta",
        _ => "Starta"
    });

    public static ServiceAction RequestedAction(string text)
    {
        var words = CommandCatalog.Words(text);
        if (words.Contains("om") && words.Contains("starta") || words.Any(word => word is "restart" or "reboot")) return ServiceAction.Restart;
        if (words.Any(word => word is "pausa" or "pause" or "suspend")) return ServiceAction.Pause;
        if (words.Any(word => word is "stoppa" or "stäng" or "stop" or "kill" or "avsluta")) return ServiceAction.Stop;
        if (words.Any(word => word is "återuppta" or "fortsätt" or "resume" or "unpause")) return ServiceAction.Resume;
        return ServiceAction.Start;
    }

    public static IReadOnlyList<ServicePlan> LocalPlans(string request, IReadOnlyList<ChatService> services)
    {
        var action = RequestedAction(request);
        string[] ignored = ["jag", "vill", "kan", "du", "att", "starta", "start", "om", "öppna", "kör", "run", "pausa", "pause", "stoppa", "stop", "stäng", "av", "återuppta", "resume", "fortsätt", "restart", "the", "please", "i", "want", "to", "projekt", "projektet", "project", "tjänst", "tjänster", "tjänsten", "tjänsterna", "servicen", "service", "services", "appen", "på", "port", "porten"];
        var parts = RequestParts(request);
        var matches = new List<ServiceChange>();
        foreach (var part in parts)
        {
            var terms = SearchWords(part).Except(ignored).Except(["page", "sidan"]).ToArray();
            if (terms.Length == 0) continue;
            var partAction = CommandCatalog.Words(part).Any(word => word is "starta" or "start" or "restart" or "pausa" or "pause" or "stoppa" or "stop" or "återuppta" or "resume")
                ? RequestedAction(part) : action;
            var options = Candidates(part, services).Where(service => terms.All(term => SearchWords(service.SearchText)
                    .Any(word => word.StartsWith(term, StringComparison.OrdinalIgnoreCase)) || Acronyms(service).Contains(term)))
                .Select(service => new ServiceChange(service, partAction == ServiceAction.Start && service.Paused ? ServiceAction.Resume : partAction))
                .Where(change => change.Service.Actions.Contains(change.Action)).ToList();
            if (options.Count > 1 && options.Count(option => option.Service.Preferred) == 1)
                options = options.Where(option => option.Service.Preferred).ToList();
            if (options.Count != 1)
                return parts.Length == 1 ? options.Take(2).Select(option => new ServicePlan([option])).ToArray() : [];
            matches.Add(options[0]);
        }
        return matches.Count == 0 ? [] : [new(matches.DistinctBy(change => change.Service.Id).ToArray())];
    }

    private static string[] SearchWords(string text) => CommandCatalog.Words(text).Select(word => word switch
    {
        "landningssida" or "landningssidan" or "landing" => "land",
        _ => word
    }).ToArray();

    public static string[] RequestParts(string request) =>
        Regex.Split(request, @"\s+(?:och|and|samt)\s+|[,+]", RegexOptions.IgnoreCase).Where(part => !string.IsNullOrWhiteSpace(part)).ToArray();

    public static IEnumerable<string> Acronyms(ChatService service) =>
        new[] { service.Name, service.Package }.OfType<string>()
            .Select(name => CommandCatalog.Words(Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2")))
            .Where(words => words.Length is >= 2 and <= 5).Select(words => string.Concat(words.Select(word => word[0])));

    public static string ExpectedPorts(ProjectCandidate project, ProjectCommand command)
    {
        if ((command.Port ?? project.Context?.DevPort) is { } port) return ":" + port + " " + UiText.T("(förväntad)");
        var standard = project.Framework switch { "nuxt" or "next" => 3000, "astro" => 4321, "vite" => 5173, _ => 0 };
        if (standard != 0) return ":" + standard + " " + UiText.T("(standardport)");
        return UiText.T("Port upptäcks vid start");
    }
}
