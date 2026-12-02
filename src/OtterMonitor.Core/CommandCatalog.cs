namespace OtterMonitor.Core;

public sealed record CommandAlias(string Name, string Directory);

public sealed record CommandTarget(string Project, string Directory, string Script, string Command, string? Fingerprint, bool Deploy, string? Environment)
{
    public bool CanAutoStart => !Deploy && Fingerprint is not null;

    public bool SameCommand(CommandTarget other) =>
        string.Equals(Directory, other.Directory, StringComparison.OrdinalIgnoreCase)
        && Script == other.Script && Command == other.Command && Deploy == other.Deploy && Environment == other.Environment;
}

public sealed record CommandApproval(string Request, CommandTarget Target);

public enum CommandHistoryStatus { Requested, Choose, Ready, Running, Finished, Stopped, Failed }

public sealed record CommandHistoryEntry(Guid Id, string Request, DateTimeOffset RequestedAt, CommandHistoryStatus Status = CommandHistoryStatus.Requested,
    CommandTarget? Target = null, Guid? QuickStartId = null, Guid? RunId = null);

public sealed record CatalogCommand(int Id, CommandTarget Target, string Folder, string? PackageName, string? Framework, bool Recommended, string[] Aliases)
{
    public string SearchText => string.Join(' ', new[] { Target.Project, Folder, PackageName, Framework, Target.Script }.Concat(Aliases));
}

public static class CommandCatalog
{
    private static readonly string[] StartWords = ["dev", "start", "serve", "develop", "watch", "preview", "run", "runserver"];
    private static readonly string[] Noise = ["jag", "vill", "kan", "du", "att", "starta", "start", "öppna", "kör", "run", "deploy", "deploya", "driftsätt", "driftsätta", "projekt", "projektet", "project", "app", "appen", "the", "please", "i", "want", "to", "launch", "till", "på"];

    public static List<CatalogCommand> Create(IEnumerable<ProjectCandidate> projects, IEnumerable<CommandAlias> aliases)
    {
        var aliasLookup = aliases.ToLookup(alias => alias.Directory, alias => alias.Name, StringComparer.OrdinalIgnoreCase);
        var commands = new List<CatalogCommand>();
        foreach (var project in projects)
        foreach (var script in project.Commands)
        {
            var words = Words(script.Label);
            var deploy = words.Contains("deploy");
            if (!deploy && !words.Intersect(StartWords).Any() && project.ServiceIcon != "docker") continue;
            var target = new CommandTarget(project.Name, project.Directory, script.Label, script.Command, script.ScriptFingerprint,
                deploy, deploy ? DeploymentEnvironment(words) : null);
            commands.Add(new(commands.Count + 1, target, Path.GetFileName(Path.TrimEndingDirectorySeparator(project.Directory)),
                project.PackageName, project.Framework ?? project.ServiceLabel, script.Recommended,
                aliasLookup[project.Directory].ToArray()));
        }
        return commands;
    }

    public static CommandTarget? CurrentTarget(CommandTarget previous)
    {
        if (ProjectOpener.LocalDirectory(previous.Directory) is not { } directory) return null;
        return Create(ProjectScanner.Inspect(directory), []).Select(item => item.Target).FirstOrDefault(previous.SameCommand);
    }

    public static CommandTarget? ApprovedTarget(string request, IEnumerable<CommandApproval> approvals)
    {
        var approved = approvals.FirstOrDefault(item => item.Request == RequestKey(request))?.Target;
        if (approved is not { CanAutoStart: true }) return null;
        var current = CurrentTarget(approved);
        return current?.CanAutoStart == true && current.Fingerprint == approved.Fingerprint ? current : null;
    }

    public static string RequestKey(string input) => string.Join(' ', input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    public static bool IsDeployment(string request) => Words(request).Any(word => word is "deploy" or "deploya" or "driftsätt" or "driftsätta");

    public static string? DeploymentEnvironment(string request) => DeploymentEnvironment(Words(request));

    private static string? DeploymentEnvironment(string[] words)
    {
        if (words.Any(word => word is "production" or "prod" or "produktion")) return "production";
        if (words.Any(word => word is "staging" or "stage" or "preprod")) return "staging";
        if (words.Contains("preview")) return "preview";
        if (words.Any(word => word is "dev" or "development" or "utveckling")) return "development";
        if (words.Contains("test")) return "test";
        return null;
    }

    public static IEnumerable<CatalogCommand> Rank(string request, IEnumerable<CatalogCommand> commands)
    {
        var terms = Words(request).Except(Noise).ToArray();
        return commands.OrderByDescending(option => terms.Intersect(Words(option.SearchText)).Count()).ThenByDescending(option => option.Recommended);
    }

    public static List<CatalogCommand> LocalMatches(string request, IEnumerable<CatalogCommand> commands)
    {
        var environment = DeploymentEnvironment(request);
        var deploy = IsDeployment(request);
        var terms = Words(request).Except(Noise).Except(deploy ? ["production", "prod", "produktion", "staging", "stage", "preprod", "preview", "dev", "development", "utveckling", "test"] : []).ToArray();
        if (terms.Length == 0) return [];
        return Rank(request, commands).Where(option => option.Target.Deploy == deploy
            && (environment is null || !deploy || option.Target.Environment == environment)
            && !terms.Except(Words(string.Join(' ', new[] { option.Target.Project, option.Folder, option.PackageName, option.Framework }.Concat(option.Aliases)))).Any())
            .GroupBy(option => (option.Target.Directory, option.Target.Project, option.Target.Deploy))
            .SelectMany(group => deploy ? group : group.Take(1)).Take(12).ToList();
    }

    public static string ProjectReference(string request) => string.Join(' ', Words(request).Except(Noise));

    public static string[] Words(string value) =>
        new string(value.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
