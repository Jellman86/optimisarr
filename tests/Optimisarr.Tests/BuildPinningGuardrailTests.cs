using System.Text.RegularExpressions;

namespace Optimisarr.Tests;

public sealed class BuildPinningGuardrailTests
{
    private static readonly Regex CommitShaRegex = new("^[0-9a-f]{40}$", RegexOptions.Compiled);
    private static readonly Regex Sha256DigestRegex = new("@sha256:[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex UsesLineRegex = new(
        @"^(?<indent>\s*)(?:-\s+)?uses\s*:\s*(?<value>.+?)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex FromInstructionRegex = new(
        @"^\s*FROM\s+(?<rest>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BlockScalarHeaderRegex = new(
        @"^(?:\s*-\s+|\s*)(?<key>[^#\s][^:]*):\s*[|>][+-]?\d*(?:\s+#.*)?$",
        RegexOptions.Compiled);

    [Fact]
    public void Every_external_github_action_is_pinned_to_a_40_character_commit_sha()
    {
        var repoRoot = FindRepoRoot();
        var workflowFiles = EnumerateActionDefinitionFiles(repoRoot).ToList();

        Assert.NotEmpty(workflowFiles);

        var violations = new List<string>();
        foreach (var file in workflowFiles)
        {
            var relativePath = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var content = File.ReadAllText(file);
            violations.AddRange(FindUnpinnedActionUses(relativePath, content));
        }

        Assert.True(
            violations.Count == 0,
            "Found unpinned external GitHub Actions references:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Codeql_init_and_analyze_actions_share_the_same_commit_sha()
    {
        var repoRoot = FindRepoRoot();
        var codeqlWorkflow = Path.Combine(repoRoot, ".github", "workflows", "codeql.yml");
        Assert.True(File.Exists(codeqlWorkflow), $"Expected {codeqlWorkflow} to exist.");

        var codeqlRefs = ExtractUsesReferences(File.ReadAllText(codeqlWorkflow))
            .Where(item => item.Reference.StartsWith("github/codeql-action/", StringComparison.Ordinal))
            .Select(item =>
            {
                var atIndex = item.Reference.LastIndexOf('@');
                return (item.Reference, Sha: atIndex >= 0 ? item.Reference[(atIndex + 1)..] : string.Empty);
            })
            .ToList();

        Assert.Contains(codeqlRefs, item => item.Reference.StartsWith("github/codeql-action/init@", StringComparison.Ordinal));
        Assert.Contains(codeqlRefs, item => item.Reference.StartsWith("github/codeql-action/analyze@", StringComparison.Ordinal));
        Assert.Single(codeqlRefs.Select(item => item.Sha).Distinct(StringComparer.Ordinal));
        Assert.Matches(CommitShaRegex, codeqlRefs[0].Sha);
    }

    [Fact]
    public void Every_external_dockerfile_from_stage_is_pinned_to_a_sha256_digest()
    {
        var repoRoot = FindRepoRoot();
        var dockerfilePath = Path.Combine(repoRoot, "Dockerfile");
        Assert.True(File.Exists(dockerfilePath), $"Expected {dockerfilePath} to exist.");

        var violations = FindUnpinnedDockerfileStages("Dockerfile", File.ReadAllText(dockerfilePath));

        Assert.True(
            violations.Count == 0,
            "Found unpinned external Dockerfile FROM instructions:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Dependabot_maintains_pinned_github_actions_and_docker_images_against_dev()
    {
        var repoRoot = FindRepoRoot();
        var dependabotPath = Path.Combine(repoRoot, ".github", "dependabot.yml");
        Assert.True(File.Exists(dependabotPath), $"Expected {dependabotPath} to exist.");

        var blocks = Regex.Split(File.ReadAllText(dependabotPath), @"(?m)^\s*-\s+package-ecosystem:\s*")
            .Skip(1)
            .ToList();

        AssertEcosystemTargetsDevAtRoot(blocks, "github-actions");
        AssertEcosystemTargetsDevAtRoot(blocks, "docker");
    }

    private static void AssertEcosystemTargetsDevAtRoot(IEnumerable<string> ecosystemBlocks, string ecosystem)
    {
        var block = ecosystemBlocks.FirstOrDefault(b =>
            b.StartsWith(ecosystem, StringComparison.Ordinal) ||
            b.StartsWith($"\"{ecosystem}\"", StringComparison.Ordinal) ||
            b.StartsWith($"'{ecosystem}'", StringComparison.Ordinal));

        Assert.NotNull(block);
        Assert.Matches(@"(?m)^\s*directory:\s*[""']?/[""']?\s*$", block);
        Assert.Matches(@"(?m)^\s*target-branch:\s*[""']?dev[""']?\s*$", block);
    }

    [Fact]
    public void Action_guardrail_rejects_tag_and_branch_refs_and_allows_commit_shas_and_local_actions()
    {
        const string sampleWorkflow = """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
                  - uses: ./.github/actions/local-helper
                  - uses: actions/setup-dotnet@v6
                  - uses: docker/login-action@main
                  - uses: 'github/codeql-action/init@v4'
                  - uses: docker://alpine:3.21
                  - uses: docker://alpine:3.21@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
                  - name: Ignore uses text inside multiline run scripts
                    run: |
                      echo "uses: actions/checkout@v7"
                  - run: |
                      echo "uses: actions/checkout@v7"
                    uses: actions/cache@v6
            """;

        var violations = FindUnpinnedActionUses("sample.yml", sampleWorkflow);

        Assert.Equal(5, violations.Count);
        Assert.Contains(violations, v => v.Contains("actions/setup-dotnet@v6", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("docker/login-action@main", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("github/codeql-action/init@v4", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("docker://alpine:3.21", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("actions/cache@v6", StringComparison.Ordinal));
    }

    [Fact]
    public void Dockerfile_guardrail_rejects_unpinned_external_stages_and_allows_internal_aliases_and_digests()
    {
        const string sampleDockerfile = """
            # syntax=docker/dockerfile:1.7
            FROM node:26-bookworm-slim@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef AS web-build
            FROM web-build AS sidecar-web-build
            FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS unpinned-sdk
            FROM scratch AS empty-stage
            FROM WEB-BUILD AS uppercase-alias
            FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:not-a-valid-digest AS bad-digest
            """;

        var violations = FindUnpinnedDockerfileStages("Dockerfile", sampleDockerfile);

        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, v => v.Contains("mcr.microsoft.com/dotnet/sdk:10.0", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("bad-digest", StringComparison.Ordinal) || v.Contains("not-a-valid-digest", StringComparison.Ordinal));
    }

    private static IEnumerable<string> EnumerateActionDefinitionFiles(string repoRoot)
    {
        var workflowsDir = Path.Combine(repoRoot, ".github", "workflows");
        if (Directory.Exists(workflowsDir))
        {
            foreach (var file in Directory.EnumerateFiles(workflowsDir, "*.*", SearchOption.TopDirectoryOnly)
                         .Where(IsYamlFile)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                yield return file;
            }
        }

        var actionsDir = Path.Combine(repoRoot, ".github", "actions");
        if (Directory.Exists(actionsDir))
        {
            foreach (var file in Directory.EnumerateFiles(actionsDir, "*.*", SearchOption.AllDirectories)
                         .Where(IsYamlFile)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                yield return file;
            }
        }
    }

    private static bool IsYamlFile(string path) =>
        path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

    private static List<string> FindUnpinnedActionUses(string fileLabel, string yamlContent)
    {
        var violations = new List<string>();
        foreach (var (lineNumber, reference) in ExtractUsesReferences(yamlContent))
        {
            if (reference.StartsWith("./", StringComparison.Ordinal))
            {
                continue;
            }

            if (reference.StartsWith("docker://", StringComparison.Ordinal))
            {
                if (!Sha256DigestRegex.IsMatch(reference))
                {
                    violations.Add($"{fileLabel}:{lineNumber}: container action '{reference}' must be pinned to @sha256:<64-hex>.");
                }

                continue;
            }

            var atIndex = reference.LastIndexOf('@');
            if (atIndex <= 0 || atIndex == reference.Length - 1)
            {
                violations.Add($"{fileLabel}:{lineNumber}: external action '{reference}' is missing a commit SHA ref.");
                continue;
            }

            var refPart = reference[(atIndex + 1)..];
            if (!CommitShaRegex.IsMatch(refPart))
            {
                violations.Add($"{fileLabel}:{lineNumber}: external action '{reference}' must be pinned to a 40-character lowercase hex commit SHA.");
            }
        }

        return violations;
    }

    private static IEnumerable<(int LineNumber, string Reference)> ExtractUsesReferences(string yamlContent)
    {
        var lines = yamlContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int? blockScalarIndent = null;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (blockScalarIndent.HasValue)
            {
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var currentIndent = line.Length - trimmed.Length;
                if (currentIndent > blockScalarIndent.Value)
                {
                    continue;
                }

                blockScalarIndent = null;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var blockMatch = BlockScalarHeaderRegex.Match(line);
            if (blockMatch.Success)
            {
                blockScalarIndent = blockMatch.Groups["key"].Index;
                continue;
            }

            var usesMatch = UsesLineRegex.Match(line);
            if (!usesMatch.Success)
            {
                continue;
            }

            var reference = StripYamlQuotesAndComment(usesMatch.Groups["value"].Value);
            if (!string.IsNullOrEmpty(reference))
            {
                yield return (i + 1, reference);
            }
        }
    }

    private static string StripYamlQuotesAndComment(string rawValue)
    {
        var value = rawValue.Trim();
        if (value.Length >= 2 && (value[0] == '\'' || value[0] == '"'))
        {
            var quote = value[0];
            var endQuote = value.IndexOf(quote, 1);
            if (endQuote > 0)
            {
                return value[1..endQuote].Trim();
            }
        }

        var commentIndex = value.IndexOf('#');
        if (commentIndex >= 0)
        {
            value = value[..commentIndex];
        }

        return value.Trim();
    }

    private static List<string> FindUnpinnedDockerfileStages(string fileLabel, string dockerfileContent)
    {
        var violations = new List<string>();
        var definedStages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (lineNumber, instruction) in EnumerateDockerfileInstructions(dockerfileContent))
        {
            var match = FromInstructionRegex.Match(instruction);
            if (!match.Success)
            {
                continue;
            }

            var tokens = match.Groups["rest"].Value
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var index = 0;
            while (index < tokens.Length && tokens[index].StartsWith("--", StringComparison.Ordinal))
            {
                index++;
            }

            if (index >= tokens.Length)
            {
                violations.Add($"{fileLabel}:{lineNumber}: malformed FROM instruction '{instruction}'.");
                continue;
            }

            var image = tokens[index];
            string? alias = null;
            if (index + 2 < tokens.Length && tokens[index + 1].Equals("AS", StringComparison.OrdinalIgnoreCase))
            {
                alias = tokens[index + 2];
            }

            var isBuiltinOrInternalStage =
                image.Equals("scratch", StringComparison.OrdinalIgnoreCase) ||
                definedStages.Contains(image);

            if (!isBuiltinOrInternalStage && !Sha256DigestRegex.IsMatch(image))
            {
                violations.Add($"{fileLabel}:{lineNumber}: external FROM image '{image}' must be pinned to @sha256:<64-hex>.");
            }

            if (!string.IsNullOrEmpty(alias))
            {
                definedStages.Add(alias);
            }
        }

        return violations;
    }

    private static IEnumerable<(int LineNumber, string Instruction)> EnumerateDockerfileInstructions(string content)
    {
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                i++;
                continue;
            }

            var startLine = i + 1;
            var combined = trimmed;
            while (combined.EndsWith('\\') && i + 1 < lines.Length)
            {
                combined = combined[..^1].TrimEnd();
                i++;
                var next = lines[i].Trim();
                if (next.Length == 0 || next.StartsWith('#'))
                {
                    continue;
                }

                combined = combined.Length == 0 ? next : $"{combined} {next}";
            }

            yield return (startLine, combined);
            i++;
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Optimisarr.slnx")) &&
                File.Exists(Path.Combine(dir.FullName, "Dockerfile")) &&
                Directory.Exists(Path.Combine(dir.FullName, ".github")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root from '{AppContext.BaseDirectory}'.");
    }
}
