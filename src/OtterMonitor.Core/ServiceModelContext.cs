using System.Text;
using System.Text.Json;

namespace OtterMonitor.Core;

/// <summary>Shares project identity across its services while retaining every candidate and distinct name.</summary>
internal static class ServiceModelContext
{
    internal static Dictionary<string, object> Build(string request, IReadOnlyList<ChatService> services,
        IReadOnlyList<ServiceChatMessage> conversation)
    {
        var projects = new Dictionary<string, Dictionary<string, object>>();
        var catalog = new Dictionary<string, Dictionary<string, object>>();
        var groups = services.GroupBy(service => (Key: service.ProjectKey ?? service.Location,
            service.Location, service.Folder, service.Package, service.Framework,
            Context: JsonSerializer.Serialize(service.Context)));
        foreach (var group in groups)
        {
            var sample = group.First();
            var context = sample.Context;
            var names = new[] { sample.Folder, sample.Package, context?.GitName, context?.ConfigTitle }
                .OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
            var projectId = "p" + (projects.Count + 1);
            var project = new Dictionary<string, object> { ["names"] = names };
            Add(project, "location", sample.Location, names.Take(1).ToArray());
            Add(project, "framework", sample.Framework);
            Add(project, "description", context?.PackageDescription);
            Add(project, "branch", context?.GitBranch);
            if (context?.DevPort is { } port) project["devPort"] = port;
            if (context?.Scripts is { Length: > 0 } scripts) project["scripts"] = scripts;
            if (context?.Modules is { Length: > 0 } modules) project["modules"] = modules;
            projects[projectId] = project;
            foreach (var service in group)
            {
                var entry = new Dictionary<string, object>
                {
                    ["project"] = projectId,
                    ["status"] = service.Paused ? "paused" : service.Running ? "running" : "stopped",
                    ["actions"] = service.Actions.Select(action => action.ToString().ToLowerInvariant()).ToArray()
                };
                Add(entry, "name", service.Name, names);
                Add(entry, "script", service.Script);
                Add(entry, "ports", service.Ports);
                if (service.Aliases.Length > 0) entry["aliases"] = service.Aliases;
                if (service.Initials.Length > 0) entry["initials"] = service.Initials;
                if (service.Preferred) entry["preferred"] = true;
                catalog["s" + service.Id] = entry;
            }
        }
        var state = new Dictionary<string, object> { ["request"] = request, ["projects"] = Rows(projects), ["services"] = Rows(catalog) };
        if (conversation.Count > 0)
            state["recent"] = conversation.TakeLast(6).Select(message =>
            {
                var entry = new Dictionary<string, object> { ["text"] = message.Text, ["fromUser"] = message.FromUser };
                if (message.Actions is { Count: > 0 } actions)
                    entry["services"] = actions.Select(action => new { name = action.Name, action = action.Action.ToString().ToLowerInvariant() });
                return entry;
            }).ToArray();
        return state;
    }

    private static void Add(Dictionary<string, object> entry, string field, string? value, string[]? existing = null)
    {
        if (!string.IsNullOrWhiteSpace(value) && existing?.Contains(value, StringComparer.Ordinal) != true) entry[field] = value;
    }

    private static string Rows(Dictionary<string, Dictionary<string, object>> entries)
    {
        var rows = new StringBuilder();
        foreach (var (id, fields) in entries)
        {
            if (rows.Length > 0) rows.Append('\n');
            rows.Append(id);
            foreach (var (name, value) in fields)
                rows.Append('\t').Append(name).Append('=').Append(value switch
                {
                    string text => Escape(text),
                    IEnumerable<string> values => string.Join(';', values.Select(Escape)),
                    _ => JsonSerializer.Serialize(value)
                });
        }
        return rows.ToString();
    }

    // Values cannot introduce another row, field or list entry. Literal backslashes remain distinguishable from escapes.
    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var character in value)
            text.Append(character switch
            {
                '\\' => "\\\\", ';' => "\\;", '\t' => "\\t", '\r' => "\\r", '\n' => "\\n",
                _ when char.IsControl(character) || character is '\u2028' or '\u2029' => "\\u" + ((int)character).ToString("x4"),
                _ => character.ToString()
            });
        return text.ToString();
    }
}
