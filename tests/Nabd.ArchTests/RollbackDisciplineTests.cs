using Xunit;

namespace Nabd.ArchTests;

/// <summary>
/// P6 spec 11 S7 — the rollback discipline, pinned at the source.
///
/// Why a source scan and not a type rule: the defect is not a type dependency, it is a
/// CALL shape. `tx.RollbackAsync(ct)` looks correct at every call site yet masks the real
/// failure when the transaction is already disposed or the token is already cancelled
/// (measured in S1: <c>ObjectDisposedException</c> and <c>OperationCanceledException</c>
/// replaced the cause and turned 422 mappings into 500s).
///
/// The only legal rollback is <c>DbCleanup.RollbackQuietlyAsync</c>, which lives in
/// SharedKernel — outside <c>src/Modules</c> — so the scan needs no allow-list: any raw
/// <c>RollbackAsync(</c> under <c>src/Modules</c> is a regression.
/// </summary>
public sealed class RollbackDisciplineTests
{
    [Fact]
    public void modules_never_call_RollbackAsync_directly()
    {
        var modules = FindModulesDirectory();
        var failures = new List<string>();

        foreach (var file in Directory.EnumerateFiles(modules, "*.cs", SearchOption.AllDirectories))
        {
            if (IsUnderBuildOutput(file)) continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(".RollbackAsync(", StringComparison.Ordinal))
                    failures.Add($"{Path.GetRelativePath(modules, file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(failures.Count == 0,
            "A module called RollbackAsync directly (P6 spec 11) — use DbCleanup.RollbackQuietlyAsync so a "
            + "disposed transaction or cancelled token cannot replace the failure being cleaned up after:\n"
            + string.Join("\n", failures));
    }

    private static bool IsUnderBuildOutput(string path) =>
        path.Split(Path.DirectorySeparatorChar)
            .Any(segment => segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                            segment.Equals("obj", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The real repo root (walk parents until src/Modules exists — never a copied tree), the same
    /// root rule PostgresFixture uses for db/migrations.
    /// </summary>
    private static string FindModulesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Modules")))
            dir = dir.Parent!;
        if (dir is null)
            throw new InvalidOperationException("src/Modules not found above the test output directory.");
        return Path.Combine(dir.FullName, "src", "Modules");
    }
}
