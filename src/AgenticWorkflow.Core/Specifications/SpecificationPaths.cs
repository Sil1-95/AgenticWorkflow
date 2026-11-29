namespace AgenticWorkflow.Core.Specifications;

/// <summary>How the workspace-relative names of specification files are compared, in one place for everything that identifies a specification set.</summary>
public static class SpecificationPaths
{
    public const int MaxLength = 400;

    /// <summary>The name as identities hold it: as the file system compares names, without regard to case on Windows.</summary>
    public static string Identity(string name) => OperatingSystem.IsWindows() ? name.ToUpperInvariant() : name;

    /// <summary>
    /// Returns <paramref name="path"/> when it is a plain workspace-relative, '/'-separated name: no traversal, drive, backslash, empty segment or control
    /// character, and bounded. Throws <see cref="ArgumentException"/> otherwise.
    /// </summary>
    public static string RequirePlain(string? path, string name)
    {
        Guard.NotBlank(path, name);

        if (path!.Length > MaxLength)
            throw new ArgumentException($"The {name} must not exceed {MaxLength} characters (was {path.Length}).", name);

        if (path.Any(c => char.IsControl(c) || c is '\\' or ':') || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new ArgumentException($"The {name} '{path}' is not a plain workspace-relative path.", name);

        return path;
    }
}
