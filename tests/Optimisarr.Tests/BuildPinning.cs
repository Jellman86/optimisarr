using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Optimisarr.Tests;

/// <summary>
/// Finds everything a build downloads by a name whose contents can change: a GitHub Action named by
/// tag, or a container image without a digest. Images started from inside a <c>run:</c> script are
/// beyond it, so scripts take theirs from the Dockerfile.
/// </summary>
internal static partial class BuildPinning
{
    private static readonly string[] SkippedDirectories =
        [".git", "node_modules", "bin", "obj", ".build", "vendor"];

    /// <param name="readLocalAction">Returns the definition behind a <c>./path</c> reference, if it is an action.</param>
    public static IEnumerable<string> CheckWorkflow(string label, string yaml, Func<string, string?> readLocalAction)
    {
        var lines = yaml.Split('\n');
        foreach (var input in ReadInputs(yaml))
        {
            var place = $"{label}:{input.Line}:";
            if (input.IsImage)
            {
                if (!IsPinnedImage(input.Reference))
                    yield return $"{place} image '{input.Reference}' needs a literal @sha256 digest.";
            }
            else if (input.Reference.StartsWith("./", StringComparison.Ordinal))
            {
                // A reusable workflow is not an action, and is checked with the other workflow files.
                if (readLocalAction(input.Reference) is not { } definition) continue;
                foreach (var violation in CheckWorkflow(input.Reference, definition, readLocalAction))
                    yield return violation;
            }
            else if (!PinnedAction().IsMatch(input.Reference))
            {
                yield return $"{place} action '{input.Reference}' needs a full commit SHA.";
            }
            else if (!NamesVersion(lines[input.Line - 1], input.Reference))
            {
                yield return $"{place} action '{input.Reference}' needs its version in a comment, such as '# v1.2.3'.";
            }
        }
    }

    public static IEnumerable<string> ActionsUsed(string yaml) =>
        ReadInputs(yaml).Where(input => !input.IsImage).Select(input => input.Reference);

    public static IEnumerable<string> FindDockerfiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory).Where(path => DockerfileName().IsMatch(Path.GetFileName(path))))
            yield return file;
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(child))) continue;
            foreach (var file in FindDockerfiles(child)) yield return file;
        }
    }

    public static IEnumerable<string> CheckDockerfile(string label, string content)
    {
        var lines = content.ReplaceLineEndings("\n").Split('\n');
        var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scratch" };

        // BuildKit downloads this image and lets it interpret the rest of the file.
        for (var i = 0; i < lines.Length && lines[i].StartsWith('#'); i++)
        {
            var syntax = SyntaxDirective().Match(lines[i]);
            if (syntax.Success && !IsPinnedImage(syntax.Groups[1].Value)) yield return Unpinned(i + 1, syntax.Groups[1].Value);
        }

        foreach (var (line, instruction) in ReadInstructions(lines))
        {
            var words = instruction.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var flags = words.Skip(1).TakeWhile(word => word.StartsWith("--", StringComparison.Ordinal)).ToList();
            var arguments = words.Skip(1 + flags.Count).ToList();
            switch (words[0].ToUpperInvariant())
            {
                case "FROM":
                    var image = arguments.FirstOrDefault() ?? "";
                    if (!stages.Contains(image) && !IsPinnedImage(image)) yield return Unpinned(line, image);
                    if (arguments.Count > 2) stages.Add(arguments[2]);
                    break;
                case "COPY" or "RUN":
                    var sources = flags
                        .SelectMany(flag => flag.StartsWith("--mount=", StringComparison.Ordinal) ? flag["--mount=".Length..].Split(',') : [flag[2..]])
                        .Where(option => option.StartsWith("from=", StringComparison.Ordinal))
                        .Select(option => option["from=".Length..]);
                    foreach (var source in sources)
                    {
                        if (!stages.Contains(source) && !int.TryParse(source, out _) && !IsPinnedImage(source))
                            yield return Unpinned(line, source);
                    }
                    break;
            }
        }

        string Unpinned(int line, string image) => $"{label}:{line}: image '{image}' needs a literal @sha256 digest.";
    }

    private sealed record Input(int Line, string Reference, bool IsImage);

    // GitHub reads these keys from these places only. The same words elsewhere, in a script or in an
    // action's own inputs, are just text.
    private static List<Input> ReadInputs(string yaml)
    {
        var inputs = new List<Input>();
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0) return inputs;

        var root = stream.Documents[0].RootNode;
        foreach (var job in Values(Child(root, "jobs")))
        {
            AddAction(job);
            AddImage(Child(job, "container"));
            foreach (var service in Values(Child(job, "services"))) AddImage(service);
            AddSteps(job);
        }

        var runs = Child(root, "runs");
        AddSteps(runs);
        // Any other value here is the action's own Dockerfile.
        if (Child(runs, "image") is YamlScalarNode { Value: { } image } && image.StartsWith("docker://", StringComparison.Ordinal))
            AddImage(Child(runs, "image"));
        return inputs;

        void AddSteps(YamlNode? parent)
        {
            if (Child(parent, "steps") is not YamlSequenceNode steps) return;
            foreach (var step in steps) AddAction(step);
        }

        void AddAction(YamlNode? node) => Add(Child(node, "uses"), isImage: false);

        void AddImage(YamlNode? node) => Add(node is YamlMappingNode ? Child(node, "image") : node, isImage: true);

        void Add(YamlNode? node, bool isImage)
        {
            if (node is not YamlScalarNode { Value: { Length: > 0 } reference }) return;
            inputs.Add(new Input((int)node.Start.Line, reference,
                isImage || reference.StartsWith("docker://", StringComparison.Ordinal)));
        }
    }

    private static YamlNode? Child(YamlNode? node, string key) =>
        (node as YamlMappingNode)?.Children.FirstOrDefault(pair => pair.Key is YamlScalarNode scalar && scalar.Value == key).Value;

    private static IEnumerable<YamlNode> Values(YamlNode? node) => (node as YamlMappingNode)?.Children.Values ?? [];

    private static IEnumerable<(int Line, string Instruction)> ReadInstructions(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsBlankOrComment(lines[i])) continue;

            var start = i;
            var instruction = new StringBuilder();
            while (true)
            {
                var text = lines[i].Trim();
                instruction.Append(text.TrimEnd('\\')).Append(' ');
                if (!text.EndsWith('\\')) break;
                // Comments and blank lines may sit between the parts of one instruction.
                do i++; while (i < lines.Length && IsBlankOrComment(lines[i]));
                if (i >= lines.Length) break;
            }

            yield return (start + 1, instruction.ToString());

            foreach (Match heredoc in Heredoc().Matches(instruction.ToString()))
            {
                // Shell arithmetic looks the same, but nothing closes it.
                var end = Array.FindIndex(lines, Math.Min(i + 1, lines.Length), line => line.Trim() == heredoc.Groups[2].Value);
                if (end >= 0) i = end;
            }
        }
    }

    private static bool IsBlankOrComment(string line) => line.AsSpan().Trim() is [] or ['#', ..];

    private static bool IsPinnedImage(string reference) => PinnedImage().IsMatch(reference);

    private static bool NamesVersion(string line, string reference)
    {
        var at = line.IndexOf(reference, StringComparison.Ordinal);
        return at >= 0 && VersionComment().IsMatch(line[(at + reference.Length)..]);
    }

    [GeneratedRegex(@"^[^@$]+@[0-9a-f]{40}$")]
    private static partial Regex PinnedAction();

    [GeneratedRegex(@"^[^@$]+@sha256:[0-9a-f]{64}$")]
    private static partial Regex PinnedImage();

    [GeneratedRegex(@"^['""]?[\s}]*\s#\s*v\d")]
    private static partial Regex VersionComment();

    [GeneratedRegex(@"^#\s*syntax\s*=\s*(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex SyntaxDirective();

    [GeneratedRegex(@"^(Dockerfile|Containerfile)(\..+)?$|\.Dockerfile$", RegexOptions.IgnoreCase)]
    private static partial Regex DockerfileName();

    [GeneratedRegex(@"<<-?(['""]?)([A-Za-z_]\w*)\1")]
    private static partial Regex Heredoc();
}
