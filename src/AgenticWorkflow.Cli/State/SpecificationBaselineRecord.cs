using System.Text.Json.Serialization;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The specification artifacts of a kept baseline, by identity: the layout, and each artifact's path and content digests. What it takes to see later what became
/// of each one; the text stays in the project. An artifact's role follows from its path under the layout.
/// </summary>
internal sealed record SpecificationBaselineRecord(
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("activeChange")] string? ActiveChange,
    [property: JsonPropertyName("workspaceFingerprint")] string WorkspaceFingerprint,
    [property: JsonPropertyName("semanticFingerprint")] string SemanticFingerprint,
    [property: JsonPropertyName("artifacts")] List<SpecificationBaselineArtifact> Artifacts)
{
    public static SpecificationBaselineRecord From(SpecificationManifest manifest)
        => new(
            manifest.Layout.Root,
            manifest.Layout.ActiveChange,
            manifest.WorkspaceFingerprint.Value,
            manifest.SemanticFingerprint.Value,
            [.. manifest.Artifacts.Select(a => new SpecificationBaselineArtifact(a.Path, a.Content.BytesDigest, a.Content.NormalizedTextDigest))]);

    /// <summary>
    /// The manifest this was written from. Throws <see cref="ArgumentException"/> when it is incomplete, names anything that is no artifact of its layout, or no
    /// longer adds up to the identities recorded with it.
    /// </summary>
    public SpecificationManifest Restore()
    {
        if (Root is null || Artifacts is null || Artifacts.Any(a => a?.Path is null))
            throw new ArgumentException("the list is incomplete");

        var manifest = new SpecificationManifest(
            new SpecificationLayout(Root, ActiveChange),
            Artifacts.Select(a => (a.Path, SpecificationContent.Recorded(a.BytesDigest, a.TextDigest))));

        if (manifest.WorkspaceFingerprint.Value != WorkspaceFingerprint || manifest.SemanticFingerprint.Value != SemanticFingerprint)
            throw new ArgumentException("the list does not match the identities recorded with it");

        return manifest;
    }
}

internal sealed record SpecificationBaselineArtifact(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("bytesDigest")] string BytesDigest,
    [property: JsonPropertyName("textDigest")] string TextDigest);
