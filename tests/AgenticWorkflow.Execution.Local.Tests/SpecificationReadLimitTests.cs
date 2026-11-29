using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>
/// What the controller is willing to read into memory as specification files: an operational bound on bytes, per file and per observation, far beyond any
/// requirement a person writes. It says nothing about how long a WHAT may be.
/// </summary>
public sealed class SpecificationReadLimitTests : IDisposable
{
    private const int MiB = 1024 * 1024;

    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");

    private readonly TempRepo _repo = TempRepo.Create();
    private readonly GitImplementationStateProvider _provider = new();

    public void Dispose() => _repo.Dispose();

    private static string Spec(int number) => $"openspec/specs/capability-{number}/spec.md";

    private void Write(string path, int bytes) => _repo.Write(path, new string('x', bytes));

    [Fact]
    public async Task A_long_specification_is_read_whole()
    {
        Write(Spec(1), MiB);

        var document = Assert.Single(await _provider.ReadDocumentsAsync(_repo.Root, Layout));

        Assert.Equal(MiB, document.Bytes.Length);
    }

    [Fact]
    public async Task A_file_beyond_the_bound_refuses_the_observation_and_names_it()
    {
        Write(Spec(1), (4 * MiB) + 1);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ReadDocumentsAsync(_repo.Root, Layout));

        Assert.Contains(Spec(1), refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.CaptureWithSpecificationAsync(_repo.Root, Layout));
    }

    [Fact]
    public async Task Files_that_together_exceed_the_bound_refuse_the_observation()
    {
        for (var number = 1; number <= 8; number++)
            Write(Spec(number), 4 * MiB);

        Assert.Equal(8, (await _provider.ReadDocumentsAsync(_repo.Root, Layout)).Count);

        Write(Spec(9), 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ReadDocumentsAsync(_repo.Root, Layout));
    }

    [Fact]
    public async Task A_large_file_that_is_no_specification_file_is_not_read_as_one()
    {
        Write("openspec/specs/capability-1/diagram.bin", 5 * MiB);

        Assert.Empty(await _provider.ReadDocumentsAsync(_repo.Root, Layout));
    }
}
