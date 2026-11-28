namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// One file of a workspace that a person changed through the product itself, while tasks may be working there. Such a change is not part of any task's
/// implementation: while the file holds one of the <see cref="AcceptedDigests"/>, a capture reports it as it was before (<see cref="AnchorDigest"/>). Content
/// the product did not write is never accepted, so any other change to the same file is observed like every other change.
/// </summary>
/// <param name="RelativePath">The file, relative to the workspace and '/'-separated.</param>
/// <param name="BaseIdentity">What the workspace's changes were relative to when the change was made; against anything else the record says nothing.</param>
/// <param name="AnchorDigest">The file's digest among the changed paths before the change, or null when it was not one of them.</param>
/// <param name="AcceptedDigests">The digests (<see cref="GitImplementationStateProvider.ContentDigest"/>) of the content the product wrote.</param>
/// <param name="TransientPath">A file that exists only while the change is being written, or null.</param>
public sealed record AuthorizedFileChange(
    string RelativePath,
    string BaseIdentity,
    string? AnchorDigest,
    IReadOnlyList<string> AcceptedDigests,
    string? TransientPath = null);

/// <summary>Where the product records the changes it made on a person's behalf. A record that cannot be read is no record: the change is then observed.</summary>
public interface IAuthorizedFileChanges
{
    AuthorizedFileChange? Find(string workspacePath);
}
