using YamlDotNet.RepresentationModel;

namespace Optimisarr.Tests;

public sealed class BuildPinningGuardrailTests
{
    private const string Sha = "3d3c42e5aac5ba805825da76410c181273ba90b1";
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Every_action_and_container_image_a_workflow_uses_is_pinned()
    {
        var root = FindRepoRoot();
        var workflows = Directory.EnumerateFiles(Path.Combine(root, ".github", "workflows"))
            .Where(path => Path.GetExtension(path) is ".yml" or ".yaml")
            .ToList();
        Assert.NotEmpty(workflows);

        AssertNone(workflows.SelectMany(path =>
            BuildPinning.CheckWorkflow(Label(root, path), File.ReadAllText(path), LocalActions(root))));
    }

    [Fact]
    public void Every_image_a_dockerfile_uses_is_pinned()
    {
        var root = FindRepoRoot();
        var dockerfiles = BuildPinning.FindDockerfiles(root).ToList();
        Assert.Contains(Path.Combine(root, "Dockerfile"), dockerfiles);

        AssertNone(dockerfiles.SelectMany(path => BuildPinning.CheckDockerfile(Label(root, path), File.ReadAllText(path))));
    }

    [Fact]
    public void Codeql_starts_and_finishes_with_the_same_version()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepoRoot(), ".github", "workflows", "codeql.yml"));
        var codeql = BuildPinning.ActionsUsed(workflow)
            .Where(reference => reference.StartsWith("github/codeql-action/", StringComparison.Ordinal))
            .Select(reference => reference.Split('@'))
            .ToList();

        Assert.Contains(codeql, parts => parts[0].EndsWith("/init", StringComparison.Ordinal));
        Assert.Contains(codeql, parts => parts[0].EndsWith("/analyze", StringComparison.Ordinal));
        Assert.Single(codeql.Select(parts => parts[1]).Distinct());
    }

    [Theory]
    [InlineData("github-actions")]
    [InlineData("docker")]
    public void Dependabot_keeps_the_pins_current_on_dev(string ecosystem)
    {
        var block = DependabotBlock(ecosystem);

        Assert.Equal("/", Text(block, "directory"));
        Assert.Equal("dev", Text(block, "target-branch"));
    }

    // Dependabot picks the newest tag it is allowed and only then compares digests. Without this rule
    // it offers the next .NET major for ever and never a patched build of the one in use.
    [Fact]
    public void Dependabot_refreshes_the_dotnet_images_within_their_major_version()
    {
        var ignored = Assert.IsType<YamlSequenceNode>(DependabotBlock("docker").Children["ignore"])
            .OfType<YamlMappingNode>()
            .Single(rule => Text(rule, "dependency-name") == "dotnet/*");

        var types = Assert.IsType<YamlSequenceNode>(ignored.Children["update-types"]);
        Assert.Equal(["version-update:semver-major"], types.Select(type => ((YamlScalarNode)type).Value));
    }

    // Dependabot does not see an image named inside a script, so a second copy of this one would go
    // stale and the seek check would test a different FFmpeg from the one that ships.
    [Fact]
    public void Ci_checks_vmaf_seeking_with_the_ffmpeg_the_dockerfile_ships()
    {
        var ci = File.ReadAllText(Path.Combine(FindRepoRoot(), ".github", "workflows", "ci.yml"));

        Assert.Contains("vmaf-ffmpeg", ci, StringComparison.Ordinal);
        Assert.DoesNotContain("mwader/static-ffmpeg", ci, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("- uses: actions/checkout@v7")]
    [InlineData("- uses: actions/checkout@main")]
    [InlineData("- uses: actions/checkout")]
    [InlineData("- uses: actions/checkout@3d3c42e # v7.0.1")]
    [InlineData("- uses: 'actions/checkout@v7'")]
    [InlineData("- { uses: actions/checkout@v7 }")]
    [InlineData("- \"uses\": actions/checkout@v7")]
    [InlineData("- uses:\n    actions/checkout@v7")]
    [InlineData("- uses: >-\n    actions/checkout@v7")]
    [InlineData("- run: |\n    echo hello\n  uses: actions/checkout@v7")]
    [InlineData("- uses: docker://alpine:3.21")]
    [InlineData("- uses: Docker://alpine:3.21")]
    [InlineData("- uses: ./checked-out-elsewhere/setup")]
    public void A_step_that_can_change_under_us_is_rejected(string step) =>
        Assert.Single(CheckSteps(step));

    [Theory]
    [InlineData("- uses: actions/checkout@" + Sha + " # v7.0.1")]
    [InlineData("- { uses: actions/checkout@" + Sha + " } # v7")]
    [InlineData("- { uses: actions/checkout@" + Sha + ", with: { ref: dev } } # v7.0.1")]
    [InlineData("- uses: actions/checkout@" + Sha + " # 0.33.1")]
    [InlineData("- uses: ./.github/workflows/reusable.yml")]
    [InlineData("- uses: docker://alpine:3.21@" + Digest)]
    [InlineData("- run: |2-\n    uses: actions/checkout@v7")]
    [InlineData("- run: \"echo\n    uses: actions/checkout@v7\"")]
    [InlineData("- uses: actions/checkout@" + Sha + " # v7.0.1\n  with:\n    uses: actions/checkout@v7")]
    public void A_pinned_step_or_text_that_only_looks_like_one_is_accepted(string step) =>
        Assert.Empty(CheckSteps(step));

    [Fact]
    public void An_action_pinned_without_its_version_is_rejected()
    {
        var violation = Assert.Single(CheckSteps($"- uses: actions/checkout@{Sha}"));

        Assert.Contains("version", violation, StringComparison.Ordinal);
        Assert.StartsWith("sample.yml:4:", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("container: node:26")]
    [InlineData("container:\n      image: node:26")]
    [InlineData("container: ${{ matrix.image }}")]
    [InlineData("services:\n      db:\n        image: postgres:18")]
    [InlineData("services: ${{ fromJSON(inputs.services) }}")]
    [InlineData("uses: some/repo/.github/workflows/build.yml@v1")]
    public void A_job_that_can_change_under_us_is_rejected(string property) =>
        Assert.Single(BuildPinning.CheckWorkflow("sample.yml", $"jobs:\n  test:\n    {property}\n", _ => null));

    [Theory]
    [InlineData("runs:\n  using: composite\n  steps:\n    - uses: actions/checkout@v7")]
    [InlineData("runs:\n  using: docker\n  image: docker://alpine:3.21")]
    [InlineData("runs:\n  using: docker\n  image: Docker://alpine:3.21")]
    [InlineData("runs:\n  using: composite\n  steps:\n    - uses: ./tools/helper\n    - uses: actions/checkout@v7")]
    public void A_local_action_is_checked_too(string definition)
    {
        var workflow = "jobs:\n  test:\n    steps:\n      - uses: ./tools/helper\n";

        var violation = Assert.Single(BuildPinning.CheckWorkflow("sample.yml", workflow,
            path => path == "./tools/helper" ? definition : null));

        Assert.StartsWith("./tools/helper:", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FROM alpine:3.21")]
    [InlineData("from alpine:3.21 as base")]
    [InlineData("FROM --platform=$BUILDPLATFORM alpine:3.21 AS base")]
    [InlineData("FROM alpine:3.21@sha256:not-a-digest")]
    [InlineData("FROM \\\n  # why this one\n  alpine:3.21")]
    [InlineData("ARG BASE=alpine:3.21\nFROM ${BASE}")]
    [InlineData("FROM scratch\nCOPY --from=nginx:latest /etc/nginx /etc/nginx")]
    [InlineData("FROM scratch\nCOPY --chmod=0755 \\\n  --from=nginx:latest /a /b")]
    [InlineData("FROM scratch\nRUN --mount=type=bind,from=alpine:3.21,target=/x true")]
    [InlineData("# syntax=docker/dockerfile:1.7\nFROM scratch")]
    [InlineData("FROM scratch\nRUN echo $((1 <<SHIFT))\nFROM alpine:3.21")]
    [InlineData("FROM scratch\nRUN --mount=type=bind,FROM=alpine:3.21,target=/x true")]
    [InlineData("FROM scratch\nRUN --mount=type=bind,\"from=alpine:3.21\",target=/x true")]
    [InlineData("FROM scratch\nONBUILD COPY --from=nginx:latest /a /b")]
    [InlineData("FROM scratch\nENV NOTE=<<EOT\nFROM alpine:3.21\nRUN <<EOT\ntrue\nEOT")]
    [InlineData("# escape=`\nFROM scratch")]
    public void A_dockerfile_image_that_can_change_under_us_is_rejected(string dockerfile) =>
        Assert.Single(BuildPinning.CheckDockerfile("Dockerfile", dockerfile));

    [Theory]
    [InlineData("FROM alpine:3.21@" + Digest + " AS base\nFROM BASE\nCOPY --from=base /a /b\nCOPY --from=0 /a /b")]
    [InlineData("# syntax=docker/dockerfile:1.7@" + Digest + "\nFROM scratch")]
    [InlineData("FROM scratch AS base\nRUN --mount=type=bind,from=base,target=/x true")]
    [InlineData("FROM scratch\nRUN <<EOT\nFROM alpine:3.21\nEOT")]
    [InlineData("FROM scratch\nRUN <<EOT\n  EOT\nFROM alpine:3.21\nEOT")]
    [InlineData("FROM scratch\n# FROM alpine:3.21")]
    [InlineData("# An ordinary comment ends the directives.\n# syntax=docker/dockerfile:1.7\nFROM scratch")]
    public void A_pinned_dockerfile_is_accepted(string dockerfile) =>
        Assert.Empty(BuildPinning.CheckDockerfile("Dockerfile", dockerfile));

    private static List<string> CheckSteps(string step) =>
        BuildPinning.CheckWorkflow("sample.yml",
            "jobs:\n  test:\n    steps:\n" + string.Join('\n', step.Split('\n').Select(line => "      " + line)) + "\n",
            _ => null).ToList();

    private static YamlMappingNode DependabotBlock(string ecosystem)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(Path.Combine(FindRepoRoot(), ".github", "dependabot.yml"))));
        var root = (YamlMappingNode)stream.Documents[0].RootNode;
        return ((YamlSequenceNode)root.Children["updates"]).OfType<YamlMappingNode>()
            .Single(block => Text(block, "package-ecosystem") == ecosystem);
    }

    private static string? Text(YamlMappingNode node, string key) => ((YamlScalarNode)node.Children[key]).Value;

    private static Func<string, string?> LocalActions(string root) => reference =>
        new[] { "action.yml", "action.yaml" }
            .Select(name => Path.Combine(root, reference, name))
            .Where(File.Exists)
            .Select(File.ReadAllText)
            .FirstOrDefault();

    private static string Label(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static void AssertNone(IEnumerable<string> violations)
    {
        var found = violations.ToList();
        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Optimisarr.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException($"No repository root above '{AppContext.BaseDirectory}'.");
    }
}
