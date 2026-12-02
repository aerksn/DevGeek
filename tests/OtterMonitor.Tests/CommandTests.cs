using System.Net;
using System.Text;
using System.Text.Json;
using OtterMonitor.Core;

internal static class CommandTests
{
    internal static async Task Run(string root, Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        var repos = Path.Combine(root, "commands");
        var laas = Path.Combine(repos, "LAAS");
        var astro = Path.Combine(repos, "Aurora_astro");
        Directory.CreateDirectory(laas);
        Directory.CreateDirectory(astro);
        var manifest = Path.Combine(laas, "package.json");
        var laasJson = """
            {"name":"nuxt-app","packageManager":"pnpm@9.0.0","dependencies":{"nuxt":"latest"},"scripts":{"predev":"echo setup","dev":"nuxt dev","lint":"example secret value"}}
            """;
        File.WriteAllText(manifest, laasJson);
        File.WriteAllText(Path.Combine(astro, "package.json"), """
            {"name":"astro-project","dependencies":{"astro":"latest"},"scripts":{"dev":"astro dev","deploy:staging":"echo staging","deploy:production":"echo production"}}
            """);
        var catalog = CommandCatalog.Create(ProjectScanner.Scan([repos]), [new("TELLS", laas)]);
        var startLaas = catalog.Single(item => item.Target.Directory == laas);
        var startAstro = catalog.Single(item => item.Target.Directory == astro && !item.Target.Deploy);
        var deploy = catalog.Where(item => item.Target.Deploy).ToList();

        await test("Command matches use folder and package metadata, aliases and deployment environments", () =>
        {
            check(startLaas is { Folder: "LAAS", PackageName: "nuxt-app", Framework: "nuxt" } && startLaas.Target.Command == "pnpm run dev"
                && startLaas.Aliases.SequenceEqual(["TELLS"]), "Project metadata or package manager is missing.");
            check(CommandCatalog.LocalMatches("Jag vill starta TELLS", catalog).Single().Id == startLaas.Id, "An alias didn't resolve.");
            check(CommandCatalog.LocalMatches("starta astro aurora projektet", catalog).Single().Id == startAstro.Id, "A reordered folder name didn't resolve.");
            check(CommandCatalog.LocalMatches("deploya aurora astro", catalog).Count == 2, "An ambiguous deployment didn't offer both environments.");
            check(CommandCatalog.LocalMatches("deploya aurora astro till produktion", catalog).Single().Target.Environment == "production", "The requested environment was ignored.");
            return Task.CompletedTask;
        });

        await test("Automatic start requires the approved request, original script and current startup hooks", () =>
        {
            var request = CommandCatalog.RequestKey("Starta TELLS");
            var approvals = new[] { new CommandApproval(request, startLaas.Target) };
            check(CommandCatalog.ApprovedTarget(" STARTA   TELLS ", approvals)?.Command == "pnpm run dev"
                && CommandCatalog.ApprovedTarget("starta LAAS", approvals) is null, "Auto-start did not honor the approved request.");
            check(deploy.All(item => !item.Target.CanAutoStart) && CommandCatalog.ApprovedTarget(request, [new(request, deploy[0].Target)]) is null,
                "A deployment could be authorized for automatic execution.");
            File.WriteAllText(manifest, laasJson.Replace("echo setup", "echo different setup", StringComparison.Ordinal));
            check(CommandCatalog.ApprovedTarget(request, approvals) is null, "A modified startup hook cleared no approval.");
            File.WriteAllText(manifest, laasJson.Replace("nuxt dev", "nuxt dev --port 1234", StringComparison.Ordinal));
            check(CommandCatalog.ApprovedTarget(request, approvals) is null, "A modified script cleared no approval.");
            File.WriteAllText(manifest, laasJson);
            return Task.CompletedTask;
        });

        await test("The Luna request contains project metadata and maps only known catalog IDs to commands", async () =>
        {
            var reply = JsonSerializer.Serialize(new { choice = startAstro.Id, alternatives = Array.Empty<int>(), alias = "astro aurora" });
            using var handler = new ModelFixture(reply);
            using var http = new HttpClient(handler);
            var interpreter = new CommandInterpreter(http);
            var interpreted = await interpreter.InterpretAsync("starta astro aurora projektet", catalog, "test-key", CancellationToken.None);
            check(interpreted.Choice?.Target.Command == "npm run dev" && interpreted.Alias == "astro aurora", "A valid choice did not resolve locally.");
            using var request = JsonDocument.Parse(handler.Body);
            var options = request.RootElement;
            using var userMessage = JsonDocument.Parse(options.GetProperty("messages")[1].GetProperty("content").GetString()!);
            check(options.GetProperty("model").GetString() == "gpt-6-luna" && !options.GetProperty("store").GetBoolean()
                && userMessage.RootElement.GetProperty("actions").EnumerateArray().Any(item => item.GetProperty("aliases").EnumerateArray().Any(alias => alias.GetString() == "TELLS"))
                && !handler.Body.Contains("example secret value") && !handler.Body.Contains("pnpm run dev")
                && !handler.Body.Contains("test-key") && !userMessage.RootElement.GetRawText().Contains(Path.GetPathRoot(repos)![..2]),
                "The model received the wrong metadata or unexpected local information.");
            handler.Reply = """{"choice":999999,"alternatives":[],"alias":null,"command":"injected command"}""";
            check((await interpreter.InterpretAsync("starta något", catalog, "test-key", CancellationToken.None)).Choice is null,
                "An unknown catalog ID mapped to a command.");
            handler.Reply = JsonSerializer.Serialize(new { choice = startAstro.Id, alternatives = deploy.Select(item => item.Id), alias = "aurora" });
            var ambiguous = await interpreter.InterpretAsync("deploya aurora astro", catalog, "test-key", CancellationToken.None);
            check(ambiguous.Choice is null && ambiguous.Alternatives.Count == 2, "An ambiguous response selected a script.");
        });
    }

    private sealed class ModelFixture(string reply) : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        public string Reply { get; set; } = reply;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var response = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = Reply } } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
