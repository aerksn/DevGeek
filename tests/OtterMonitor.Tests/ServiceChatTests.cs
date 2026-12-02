using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OtterMonitor.Core;

internal static class ServiceChatTests
{
    internal static async Task Run(string root, Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        ChatService[] services =
        [
            new(1, "TELLS", "LAAS", "tells", "nuxt", [], "pnpm run dev", ":3000", false, false, [ServiceAction.Start]),
            new(2, "Aurora_astro", "Aurora_astro", "aurora", "astro", [], "bun run dev", ":4321", true, false,
                [ServiceAction.Start, ServiceAction.Restart, ServiceAction.Pause, ServiceAction.Stop])
        ];
        await test("Service chat uses only selected folders and discovers local Docker containers independently of project paths", () =>
        {
            string[] roots = [@"C:\repos", @"D:\Projects"];
            check(ServiceChatScope.Includes(@"C:\repos", roots) && ServiceChatScope.Includes(@"c:\REPOS\Aurora\app", roots)
                && !ServiceChatScope.Includes(@"C:\repos-other\app", roots) && !ServiceChatScope.Includes(@"C:\repos\..\other", roots)
                && !ServiceChatScope.Includes(@"D:\repos\app", roots) && !ServiceChatScope.Includes(@"C:\Users\someone\code", roots)
                && !ServiceChatScope.Includes("relative", roots) && !ServiceChatScope.Includes(null, roots)
                && ServiceChatScope.Includes(@"D:\Projects\web", roots) && !ServiceChatScope.Includes(@"C:\repos\app", []),
                "Project scope escaped the selected folders or allowed implicit access before folder selection.");
            check(ServiceChatScope.NormalizeRoots([@"C:\repos\", @"c:\REPOS", "relative"]).Count == 1, "Duplicate or relative roots were saved.");
            var store = new SettingsStore(Path.Combine(root, "selected-folders"));
            store.Save(new Settings { ProjectRoots = roots.ToList() });
            check(store.Load().ProjectRoots!.SequenceEqual(roots) && new Settings().ProjectRoots is { Count: 0 },
                "Selected folders did not survive saving or a new installation received implicit folder access.");
            store.Save(new Settings { ProjectRoots = null });
            check(store.Load().ProjectRoots is { Count: 0 }, "Legacy automatic-folder settings did not open folder selection.");
            using (var current = Process.GetCurrentProcess())
            {
                var resolver = new ProjectNameResolver();
                var identity = resolver.Resolve(current.Id, current.StartTime.ToUniversalTime(), [Environment.CurrentDirectory]);
                check(identity is not null && resolver.Resolve(current.Id, current.StartTime.ToUniversalTime(), []) is null,
                    "A cached process identity survived removal of its allowed folders.");
            }
            const string inspect = """
                [
                  {"Id":"aaaaaaaaaaaaaaaa","Name":"/no-ports","State":{"Running":true,"Paused":false},"Config":{"Labels":{"com.docker.compose.project.working_dir":"D:\\other"}},"NetworkSettings":{"Ports":{}}},
                  {"Id":"bbbbbbbbbbbbbbbb","Name":"/stopped","State":{"Running":false,"Paused":false},"NetworkSettings":{"Ports":null}},
                  {"Id":"cccccccccccccccc","Name":"/paused","State":{"Running":true,"Paused":true},"NetworkSettings":{"Ports":{}}}
                ]
                """;
            var containers = DockerService.ParseContainers(inspect, "npipe://./pipe/docker_engine");
            check(containers.Count == 3 && containers[0].Directory == @"D:\other" && containers[0].Ports.Count == 0
                && !containers[1].Running && containers[2].Paused, "Docker container discovery depended on published ports, running state or project directory.");
            check(DockerService.ParseInspect(inspect, "npipe://./pipe/docker_engine").Count == 0
                && containers.All(container => container.ControlEntry.ContainerId == container.Id), "Portless Docker controls lost their exact container identity.");
            var next = DockerService.ParseContainers(inspect.Replace("/no-ports", "/new-service", StringComparison.Ordinal), "npipe://./pipe/docker_engine");
            check(next[0].Name == "new-service", "The next Docker snapshot retained a stale container name.");
            return Task.CompletedTask;
        });
        await test("Service history preserves runtime icons and older saved actions keep a valid fallback", () =>
        {
            var store = new SettingsStore(Path.Combine(root, "service-icon-history"));
            var action = new ServiceChatAction("database", ServiceAction.Start, "docker start example", ":5432", "Done") { ServiceIcon = "docker" };
            store.Save(new Settings { ServiceChatHistory = [new("Done", false, [action])] });
            check(store.Load().ServiceChatHistory.Single().Actions!.Single().ServiceIcon == "docker", "Runtime identity was lost from saved history.");
            File.WriteAllText(store.FilePath, """{"Version":1,"QuickStarts":[],"ServiceChatHistory":[{"Text":"Done","FromUser":false,"Actions":[{"Name":"legacy","Action":0,"Command":"npm run dev","Ports":":3000","Result":"Done"}]}]}""");
            check(store.Load().ServiceChatHistory.Single().Actions!.Single().ServiceIcon == "tcp", "Old history without icon metadata could not be loaded.");
            return Task.CompletedTask;
        });

        await test("Service chat combines several services and different actions into one plan and caps ambiguous proposals", () =>
        {
            var plans = ServiceChat.LocalPlans("starta TELLS och starta om Aurora", services);
            check(plans.Count == 1 && plans[0].Changes.Count == 2 && plans[0].Changes[0].Action == ServiceAction.Start
                && plans[0].Changes[1].Action == ServiceAction.Restart, "A batch request became alternatives or lost an action.");
            check(ServiceChat.LocalPlans("pausa astro aurora projektet", services).Single().Changes.Single().Action == ServiceAction.Pause,
                "A reordered name did not resolve for pause.");
            check(ServiceChat.LocalPlans("stoppa okänd tjänst", services).Count == 0, "An unmatched service was offered.");
            var ambiguous = Enumerable.Range(1, 8).Select(id => services[0] with { Id = id, Name = "web", Folder = "web" }).ToArray();
            check(ServiceChat.LocalPlans("starta web", ambiguous).Count == 2, "The UI could receive more than two alternatives.");
            var paused = services[1] with { Paused = true, Actions = [ServiceAction.Resume, ServiceAction.Stop] };
            check(ServiceChat.LocalPlans("starta aurora", [paused]).Single().Changes.Single().Action == ServiceAction.Resume,
                "Start of a paused service did not mean resume.");
            return Task.CompletedTask;
        });

        await test("JEV and Luna map multiple service actions to known IDs and reject unavailable operations", async () =>
        {
            using var handler = new ModelFixture();
            using var http = new HttpClient(handler);
            var interpreter = new ServiceInterpreter(http);
            handler.Reply = """
                {"answers":{"request_kind":{"choice":"multiple"},"target_count":{"choice":"2"},"service_1":{"choice":"s1"},"operation_1":{"choice":"start"},"service_2":{"choice":"s2"},"operation_2":{"choice":"restart"}}}
                """;
            var plans = await interpreter.InterpretAsync("starta TELLS och starta om Aurora", services, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Single().Changes.OrderBy(change => change.Service.Id).Select(change => change.Action).SequenceEqual([ServiceAction.Start, ServiceAction.Restart]),
                "JEV did not preserve the multiple requested actions.");
            handler.Reply = handler.Reply.Replace("\"multiple\"", "\"single\"", StringComparison.Ordinal);
            plans = await interpreter.InterpretAsync("starta TELLS och starta om Aurora", services, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Single().Changes.Count == 2, "A conflicting overall scope answer erased an explicitly named target.");
            using (var request = JsonDocument.Parse(handler.Body))
                check(request.RootElement.GetProperty("questions").EnumerateObject().Count() == 4 && handler.Uri == "https://api.typesafe.ai/v1/systemone"
                    && !handler.Body.Contains("pnpm run dev") && !handler.Body.Contains("test-key"),
                    "JEV received the wrong request shape or local execution details.");
            handler.Reply = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content =
                """{"request_kind":"multiple","plans":[{"actions":[{"id":1,"action":"start"},{"id":2,"action":"stop"}]},{"actions":[{"id":999,"action":"start"}]}]}""" } } } });
            plans = await interpreter.InterpretAsync("starta TELLS och stoppa Aurora", services, [], ServiceModel.Luna, "test-key", CancellationToken.None);
            check(plans.Count == 1 && plans[0].Changes.Count == 2, "Luna accepted an unknown ID or lost a batch action.");
            handler.Reply = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content =
                """{"request_kind":"single","plans":[{"actions":[{"id":1,"action":"pause"}]}]}""" } } } });
            check((await interpreter.InterpretAsync("pausa TELLS", services, [], ServiceModel.Luna, "test-key", CancellationToken.None)).Count == 0,
                "An unsupported operation was accepted.");
            handler.Reply = """{"answers":{"target_count":{"choice":"1"},"operation":{"choice":"none"}}}""";
            var largeCatalog = Enumerable.Range(1, 260).Select(id => services[0] with { Id = id }).ToArray();
            await interpreter.InterpretAsync("starta TELLS", largeCatalog, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            using var bounded = JsonDocument.Parse(handler.Body);
            var state = bounded.RootElement.GetProperty("state");
            check(bounded.RootElement.GetProperty("questions").EnumerateObject().Count() == 3
                && ReadRows(state.GetProperty("services")).Count == 250, "Model metadata exceeded the bounded service catalog.");
        });

        await test("Landing-page requests match folder names and single-service interpretations cannot start every repository copy", async () =>
        {
            var landing = services[0] with { Id = 3, Name = "auroraidentityland", Folder = "auroraidentity_land", Package = "auroraidentityland",
                Location = @"aurora\auroraidentity_land", Preferred = true };
            var application = services[0] with { Name = "auroraidentity", Folder = "auroraidentity", Package = "auroraidentity",
                Location = @"aurora\auroraidentity", Preferred = true };
            var copies = Enumerable.Range(4, 7).Select(id => application with { Id = id, Location = @"aurora-step" + id + @"\auroraidentity", Preferred = false }).ToArray();
            ChatService[] catalog = [application, landing, .. copies];
            check(ServiceChat.LocalPlans("starta auroraidentity landningssidan", catalog).Single().Changes.Single().Service.Id == 3
                && ServiceChat.LocalPlans("starta aurora landningssidan", catalog).Single().Changes.Single().Service.Id == 3,
                "The folder name alone did not identify the landing page.");
            var otherProject = services[0] with { Name = "nerve-town", Folder = "NerveTown", Package = "nerve-town" };
            check(ServiceChat.LocalPlans("starta NT", [otherProject]).Single().Changes.Single().Service.Id == otherProject.Id
                && ServiceChat.LocalPlans("starta BF", [otherProject with { Name = "BlueFalcon", Folder = "blue-falcon" }]).Single().Changes.Count == 1,
                "Project initials require a special project alias.");
            using var handler = new ModelFixture();
            using var http = new HttpClient(handler);
            handler.Reply = """
                {"answers":{"target_count":{"choice":"1"},"operation":{"choice":"start"},"service":{"choice":"s3","probabilities":{"s3":0.98,"s1":0.02}},
                "s1":{"choice":"start","probabilities":{"start":1}},"s4":{"choice":"start","probabilities":{"start":1}}}}
                """;
            var plans = await new ServiceInterpreter(http).InterpretAsync("starta auroraidentity landningssidan", catalog, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Count == 1 && plans[0].Changes.Single().Service.Id == 3,
                "Independent positive answers for application copies overrode the single-service identity choice.");
            using (var body = JsonDocument.Parse(handler.Body))
                check(ReadRows(body.RootElement.GetProperty("state").GetProperty("projects")).Values.Any(project =>
                    project["names"].Split(';').Contains("auroraidentity_land")
                    && project.GetValueOrDefault("location") == landing.Location.Replace("\\", "\\\\"))
                    && !handler.Body.Contains("description"), "The model did not receive complete names and relative locations.");
            handler.Reply = """
                {"answers":{"target_count":{"choice":"1"},"operation":{"choice":"start"},"service":{"choice":"s1","probabilities":{"s1":0.55,"s4":0.45}}}}
                """;
            plans = await new ServiceInterpreter(http).InterpretAsync("starta auroraidentity", catalog, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Count == 2 && plans.All(plan => plan.Changes.Count == 1), "Ambiguous project copies were combined into one startup batch.");
        });

        await test("Compact model context shares project metadata while preserving scripts, identity, copies and action permissions", async () =>
        {
            var context = new ProjectContext("A sample project", ["dev", "preview"], ["@nuxt/icon"], "Sample title", 5191, "sample-git", "feature/example");
            var dev = services[0] with { Name = "sample", Folder = "sample", Package = "sample", Location = "sample", ProjectKey = @"C:\projects\sample",
                Script = "dev", Aliases = ["custom-name"], Context = context, Preferred = true };
            var preview = dev with { Id = 3, Name = "sample · preview", Script = "preview", Preferred = false };
            var copy = dev with { Id = 4, ProjectKey = @"D:\other\sample" };
            using var handler = new ModelFixture { Reply = """{"answers":{"target_count":{"choice":"1"},"operation":{"choice":"none"}}}""" };
            using var http = new HttpClient(handler);
            await new ServiceInterpreter(http).InterpretAsync("Kan du hjälpa mig att starta utvecklingsversionen av sample när du har möjlighet", [dev, preview, copy], [], ServiceModel.Jev, "test-key", CancellationToken.None);
            using var body = JsonDocument.Parse(handler.Body);
            var state = body.RootElement.GetProperty("state");
            var catalog = ReadRows(state.GetProperty("services"));
            var projects = ReadRows(state.GetProperty("projects"));
            var project = projects[catalog["s1"]["project"]];
            check(projects.Count == 2 && catalog["s1"]["project"] == catalog["s3"]["project"]
                && catalog["s1"]["project"] != catalog["s4"]["project"],
                "Scripts duplicated shared metadata or different selected roots were conflated.");
            check(project["names"] == "sample;sample-git;Sample title" && project["branch"] == "feature/example" && project["devPort"] == "5191"
                && project["scripts"] == "dev;preview" && project["modules"] == "@nuxt/icon"
                && project["description"] == "A sample project" && project["framework"] == "nuxt",
                "Compaction lost project identity, script names or runtime/Git metadata.");
            check(!project.ContainsKey("location") && !state.TryGetProperty("recent", out _)
                && !catalog["s1"].ContainsKey("name") && catalog["s3"]["script"] == "preview"
                && catalog["s1"]["aliases"] == "custom-name" && catalog["s1"]["actions"] == "start"
                && !handler.Body.Contains("C:\\\\projects") && !handler.Body.Contains("pnpm run dev"),
                "The wire payload retained redundant values, omitted permissions or exposed local execution details.");
            var questions = body.RootElement.GetProperty("questions");
            check(questions.EnumerateObject().Count() == 3 && questions.GetProperty("service").GetProperty("criteria").GetProperty("s1").ValueKind == JsonValueKind.Null,
                "A long single-service request created speculative target slots or duplicated candidate descriptions.");
        });

        await test("Row metadata preserves delimiters, Unicode and conversation without creating extra services for either model", async () =>
        {
            const string description = "Linje ett\ns999\tproject=p999\r\nRad två; preview\\n\u2028\u0085";
            var service = services[0] with
            {
                Name = "Måne;api\tλ", Folder = "Måne;api\tλ", Package = null, Location = "Måne;api\tλ", Script = "dev\tpreview",
                Aliases = ["first\talias;one"],
                Context = new(description, ["dev\tpreview"], ["@nuxt/icon;extra"], null, null, "git;main", "feature/x=y")
            };
            const string input = "starta test\npausa annat";
            var recent = Enumerable.Range(1, 8).Select(index => new ServiceChatMessage("message-" + index, true)).ToArray();
            recent[7] = new(description, false, [new("Resultat\tett;två", ServiceAction.Start, "npm run dev", ":3000", "")]);
            foreach (var model in new[] { ServiceModel.Jev, ServiceModel.Luna })
            {
                using var handler = new ModelFixture { Reply = model == ServiceModel.Jev
                    ? """{"answers":{"target_count":{"choice":"1"},"operation":{"choice":"none"}}}"""
                    : JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = """{"request_kind":"single","plans":[]}""" } } } }) };
                using var http = new HttpClient(handler);
                await new ServiceInterpreter(http).InterpretAsync(input, [service], recent, model, "test-key", CancellationToken.None);
                using var wire = JsonDocument.Parse(handler.Body);
                using var state = JsonDocument.Parse(model == ServiceModel.Jev ? wire.RootElement.GetProperty("state").GetRawText()
                    : wire.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
                var catalog = ReadRows(state.RootElement.GetProperty("services"));
                var projects = ReadRows(state.RootElement.GetProperty("projects"));
                check(catalog.Count == 1 && catalog.ContainsKey("s1") && projects.Count == 1,
                    "Metadata delimiters created a fake service or project row.");
                var project = projects[catalog["s1"]["project"]];
                check(project["description"] == "Linje ett\\ns999\\tproject=p999\\r\\nRad två\\; preview\\\\n\\u2028\\u0085"
                    && project["names"] == "Måne\\;api\\tλ;git\\;main" && project["branch"] == "feature/x=y"
                    && project["scripts"] == "dev\\tpreview" && project["modules"] == "@nuxt/icon\\;extra"
                    && catalog["s1"]["script"] == "dev\\tpreview" && catalog["s1"]["aliases"] == "first\\talias\\;one",
                    "Row escaping lost metadata, confused list boundaries or changed Unicode names.");
                var history = state.RootElement.GetProperty("recent");
                check(state.RootElement.GetProperty("request").GetString() == input && history.GetArrayLength() == 6
                    && history[0].GetProperty("text").GetString() == "message-3" && history[5].GetProperty("text").GetString() == description
                    && history[5].GetProperty("services")[0].GetProperty("name").GetString() == "Resultat\tett;två",
                    "Converting catalog rows changed the request or lost recent conversation and results.");
            }
        });

        await test("Model-detected batches without separators use counted targets and reject duplicate or unsupported choices", async () =>
        {
            using var handler = new ModelFixture();
            using var http = new HttpClient(handler);
            var interpreter = new ServiceInterpreter(http);
            const string count = """{"answers":{"target_count":{"choice":"2"}}}""";
            const string batch = """{"answers":{"service_1":{"choice":"s1"},"operation_1":{"choice":"start"},"service_2":{"choice":"s2"},"operation_2":{"choice":"restart"}}}""";
            handler.Replies.Enqueue(count); handler.Replies.Enqueue(batch);
            var plans = await interpreter.InterpretAsync("start both services", services, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Single().Changes.Count == 2 && handler.Bodies.Count == 2, "An inferred batch was truncated to one service.");
            handler.Replies.Enqueue(count); handler.Replies.Enqueue(batch.Replace("\"s2\"", "\"s1\"", StringComparison.Ordinal));
            check((await interpreter.InterpretAsync("start both services", services, [], ServiceModel.Jev, "test-key", CancellationToken.None)).Count == 0,
                "A duplicate target was accepted in a batch.");
            handler.Replies.Enqueue(count); handler.Replies.Enqueue(batch.Replace("\"restart\"", "\"deploy\"", StringComparison.Ordinal));
            check((await interpreter.InterpretAsync("start both services", services, [], ServiceModel.Jev, "test-key", CancellationToken.None)).Count == 0,
                "An unsupported model action was accepted.");
        });

        await test("Large service batches retain every target and reject the entire plan if a later target is unknown", async () =>
        {
            var catalog = Enumerable.Range(1, 9).Select(id => services[0] with { Id = id, Name = "service-" + id }).ToArray();
            var request = string.Join(" och ", catalog.Select(service => "starta " + service.Name));
            var first = JsonSerializer.Serialize(new { answers = Enumerable.Range(1, 8).SelectMany(id => new[]
            {
                new KeyValuePair<string, object>("service_" + id, new { choice = "s" + id }),
                new KeyValuePair<string, object>("operation_" + id, new { choice = "start" })
            }).ToDictionary() });
            const string last = """{"answers":{"service_9":{"choice":"s9"},"operation_9":{"choice":"start"}}}""";
            using var handler = new ModelFixture();
            using var http = new HttpClient(handler);
            var interpreter = new ServiceInterpreter(http);
            handler.Replies.Enqueue(first); handler.Replies.Enqueue(last);
            var plans = await interpreter.InterpretAsync(request, catalog, [], ServiceModel.Jev, "test-key", CancellationToken.None);
            check(plans.Single().Changes.Select(change => change.Service.Id).SequenceEqual(Enumerable.Range(1, 9)),
                "A batch crossing the request boundary lost a target.");
            handler.Replies.Enqueue(first); handler.Replies.Enqueue(last.Replace("\"s9\"", "\"none\"", StringComparison.Ordinal));
            check((await interpreter.InterpretAsync(request, catalog, [], ServiceModel.Jev, "test-key", CancellationToken.None)).Count == 0,
                "A later unresolved target exposed an incomplete batch for approval.");
        });

        await test("Project context reads package metadata, runtime config and Git identity without copying configuration secrets", () =>
        {
            var project = Path.Combine(root, "context-fixture", "NerveTown");
            Directory.CreateDirectory(Path.Combine(project, ".git"));
            File.WriteAllText(Path.Combine(project, "package.json"),
                """{"name":"nerve-town","description":"Example development project","scripts":{"dev":"nuxt dev","start":"nuxt start"},"dependencies":{"nuxt":"latest"}}""");
            File.WriteAllText(Path.Combine(project, "nuxt.config.ts"),
                """export default defineNuxtConfig({ devServer: { port: 5179 }, modules: ['@nuxt/icon'], app: { head: { title: 'NerveTown' } }, runtimeConfig: { secret: 'DO-NOT-INCLUDE' } })""");
            File.WriteAllText(Path.Combine(project, ".git", "config"),
                "[remote \"origin\"]\n url = https://private-credential@example.test/team/NerveTown.git\n");
            File.WriteAllText(Path.Combine(project, ".git", "HEAD"), "ref: refs/heads/main\n");
            var candidate = ProjectScanner.Inspect(project).Single();
            var context = candidate.Context!;
            var json = JsonSerializer.Serialize(context);
            check(context.GitName == "NerveTown" && context.GitBranch == "main" && context.ConfigTitle == "NerveTown"
                && context.DevPort == 5179 && context.Modules.SequenceEqual(["@nuxt/icon"]) && context.Scripts.SequenceEqual(["dev","start"]),
                "The scanner lost project identity, framework settings or script names.");
            check(!json.Contains("DO-NOT-INCLUDE") && !json.Contains("private-credential") && !json.Contains("example.test"),
                "Raw config or the authenticated remote URL leaked into model metadata.");
            var child = Path.Combine(project, "child");
            Directory.CreateDirectory(child);
            check(ProjectNameResolver.FromPaths(project, [], []) is null
                && ProjectNameResolver.FromPaths(project, [], [project])?.Name == "nerve-town"
                && ProjectNameResolver.FromPaths(child, [], [child])?.Directory == child,
                "Project name resolution read metadata outside the chosen folder boundary.");
            return Task.CompletedTask;
        });

        await test("Selected project folders bound parent lockfiles and redirected Git metadata", () =>
        {
            var parent = Path.Combine(root, "bounded-context");
            var child = Path.Combine(parent, "web");
            Directory.CreateDirectory(child);
            Directory.CreateDirectory(Path.Combine(parent, ".git"));
            File.WriteAllText(Path.Combine(parent, "bun.lock"), "");
            File.WriteAllText(Path.Combine(parent, ".git", "config"), "[remote \"origin\"]\n url = https://example.invalid/parent-project.git\n");
            File.WriteAllText(Path.Combine(parent, ".git", "HEAD"), "ref: refs/heads/main\n");
            File.WriteAllText(Path.Combine(child, "package.json"), """{"name":"web","scripts":{"dev":"vite"}}""");
            var selected = ProjectScanner.Scan([child]).Single();
            check(selected.Recommended.Command == "npm run dev" && selected.Context?.GitName is null,
                "A selected subfolder inherited metadata from an unselected parent.");
            var inherited = ProjectScanner.Scan([parent]).Single();
            check(inherited.Recommended.Command == "bun run dev" && inherited.Context?.GitName == "parent-project",
                "A workspace lost metadata from a parent inside its selected root.");
            File.WriteAllText(Path.Combine(child, ".git"), "gitdir: ../.git\n");
            check(ProjectScanner.Scan([child]).Single().Context?.GitName is null,
                "A Git worktree pointer read metadata outside the selected folder.");
            Directory.CreateDirectory(Path.Combine(child, ".metadata"));
            File.WriteAllText(Path.Combine(child, ".git"), "gitdir: .metadata\n");
            File.WriteAllText(Path.Combine(child, ".metadata", "commondir"), "../../.git\n");
            check(ProjectScanner.Scan([child]).Single().Context?.GitName is null,
                "A Git common-directory pointer read metadata outside the selected folder.");
            return Task.CompletedTask;
        });

        await test("Pausing a real service freezes its work and resumes the same process, including on disposal", async () =>
        {
            var heartbeat = Path.Combine(root, "pause-heartbeat.json");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--fixture-heartbeat"); start.ArgumentList.Add(heartbeat);
            using var process = Process.Start(start)!;
            using var suspension = new ServiceSuspension();
            try
            {
                var until = DateTime.UtcNow.AddSeconds(5);
                while (!File.Exists(heartbeat) && DateTime.UtcNow < until) await Task.Delay(25);
                await Task.Delay(100);
                var fixture = JsonSerializer.Deserialize<Heartbeat>(ReadHeartbeat(heartbeat))!;
                var entry = new PortEntry(fixture.Port, "127.0.0.1", process.Id, process.ProcessName, "TCP", process.StartTime.ToUniversalTime());
                suspension.Pause("test", null, entry);
                var paused = ReadHeartbeat(heartbeat);
                await Task.Delay(150);
                check(suspension.IsPaused("test") && ReadHeartbeat(heartbeat) == paused && !process.HasExited, "The service kept doing work while paused.");
                suspension.Resume("test");
                await Task.Delay(150);
                check(!suspension.IsPaused("test") && ReadHeartbeat(heartbeat) != paused && !process.HasExited, "Resume did not continue the original service.");
                suspension.Pause("test", null, entry);
                paused = ReadHeartbeat(heartbeat);
                suspension.Dispose();
                await Task.Delay(150);
                check(ReadHeartbeat(heartbeat) != paused, "Closing the suspension owner stranded a paused service.");
            }
            finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        });
    }

    internal sealed record Heartbeat(int Port, long Tick);
    private static Dictionary<string, Dictionary<string, string>> ReadRows(JsonElement value) => value.GetString()!
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'))
        .ToDictionary(fields => fields[0], fields => fields.Skip(1).Select(field => field.Split('=', 2)).ToDictionary(field => field[0], field => field[1]));
    private static string ReadHeartbeat(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }
    private sealed class ModelFixture : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        public string Uri { get; private set; } = "";
        public string Reply { get; set; } = "";
        public Queue<string> Replies { get; } = new();
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri!.ToString();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Bodies.Add(Body);
            return new(HttpStatusCode.OK) { Content = new StringContent(Replies.Count > 0 ? Replies.Dequeue() : Reply, Encoding.UTF8, "application/json") };
        }
    }
}
