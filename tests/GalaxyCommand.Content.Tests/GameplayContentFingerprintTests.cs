using GalaxyCommand.Content;

namespace GalaxyCommand.Content.Tests;

public sealed class GameplayContentFingerprintTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"galaxy-command-fingerprints-{Guid.NewGuid():N}");

    [Fact]
    public void GameplayFingerprintIgnoresFallbackAndDialoguePresentation()
    {
        string values = DialogueValues("First line", "First speaker", "First response", "continue");
        ResolvedContentSet original = Resolve(Definition("dialogue", "arrival", "Arrival", values));
        string editedValues = DialogueValues("Edited line", "Edited speaker", "Edited response", "continue");
        ResolvedContentSet edited = Resolve(Definition("dialogue", "arrival", "Revised arrival", editedValues));

        Assert.Equal(Fingerprint(original, "core/dialogue/arrival"), Fingerprint(edited, "core/dialogue/arrival"));
        Assert.NotEqual(original.CatalogFingerprint, edited.CatalogFingerprint);
    }

    [Fact]
    public void GameplayFingerprintDetectsDialogueTransitionEdits()
    {
        ResolvedContentSet original = Resolve(Definition(
            "dialogue", "arrival", "Arrival", DialogueValues("Line", "Speaker", "Response", "continue")));
        ResolvedContentSet edited = Resolve(Definition(
            "dialogue", "arrival", "Arrival", DialogueValues("Line", "Speaker", "Response", "leave")));

        Assert.NotEqual(Fingerprint(original, "core/dialogue/arrival"), Fingerprint(edited, "core/dialogue/arrival"));
    }

    [Fact]
    public void GameplayFingerprintUsesTheNeutralNumericValue()
    {
        ResolvedContentSet original = Resolve(Definition("material", "iron", "Iron", """{"density":1}"""));
        ResolvedContentSet edited = Resolve(Definition("material", "iron", "Localized Iron", """{"density":1.0}"""));

        Assert.Equal(Fingerprint(original, "core/material/iron"), Fingerprint(edited, "core/material/iron"));
    }

    [Fact]
    public void GameplayFingerprintKeepsDirectReferencesInCanonicalOrder()
    {
        string iron = Definition("material", "iron", "Iron", "{}");
        string copper = Definition("material", "copper", "Copper", "{}");
        ResolvedContentSet original = Resolve(iron, copper, Definition(
            "ship-design", "scout", "Scout", "{}", """["core/material/iron","core/material/copper"]"""));
        ResolvedContentSet reordered = Resolve(copper, iron, Definition(
            "ship-design", "scout", "Scout", "{}", """["core/material/copper","core/material/iron"]"""));
        ResolvedContentSet changed = Resolve(iron, copper, Definition(
            "ship-design", "scout", "Scout", "{}", """["core/material/iron"]"""));

        Assert.Equal(Fingerprint(original, "core/ship-design/scout"), Fingerprint(reordered, "core/ship-design/scout"));
        Assert.NotEqual(Fingerprint(original, "core/ship-design/scout"), Fingerprint(changed, "core/ship-design/scout"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private ResolvedContentSet Resolve(params string[] definitions)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "package.json"),
            """
            {"format":"galaxy-command-content-package","schemaVersion":1,"packageId":"core","packageVersion":"1.0.0",
            "dependencies":[],"documents":[{"path":"definitions.json","kind":"definitions"}]}
            """);
        File.WriteAllText(Path.Combine(_root, "definitions.json"),
            $$"""{"format":"galaxy-command-content-definitions","schemaVersion":5,"definitions":[{{string.Join(',', definitions)}}]}""");
        ContentKindRegistry kinds = new([ContentKind.Create("dialogue"), ContentKind.Create("material"), ContentKind.Create("ship-design")]);
        ContentValidationResult result = ContentPipeline.Validate([_root], new(ContentJsonLimits.ProductionDefaults, kinds, 1));
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics));
        return result.Content!;
    }

    private static string Fingerprint(ResolvedContentSet resolved, string key) =>
        resolved.GameplayFingerprints[QualifiedContentKey.Parse(key)];

    private static string Definition(string kind, string id, string fallback, string values, string references = "[]") =>
        $$"""{"kind":"{{kind}}","id":"{{id}}","fallback":"{{fallback}}","values":{{values}},"references":{{references}}}""";

    private static string DialogueValues(string line, string speaker, string response, string outcome)
    {
        return $$$"""
            {"roles":[],"initialNodeId":"start","repeatability":"repeatable","startConditions":[],"memories":[],
             "nodes":[{"id":"start","segments":[{"id":"line","order":0,"text":{{{DialogueText(line)}}},"speaker":{{{DialogueText(speaker)}}}}],
               "choices":[{"id":"accept","order":0,"label":{{{DialogueText(response)}}},"transition":{"kind":"complete","outcomeId":"{{{outcome}}}"},
                  "repeatability":"repeatable","offerConditions":[],"admissionConditions":[],"memoryIds":[]}]}]}
            """;
    }

    private static string DialogueText(string fallback) =>
        $$"""{"resourceKey":"dialogue.test.line","invariantFallback":"{{fallback}}","markup":"plain-text","arguments":[]}""";
}
