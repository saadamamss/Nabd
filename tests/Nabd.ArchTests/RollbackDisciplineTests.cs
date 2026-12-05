using System.Text;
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
///
/// P6 spec 12 S1: the scan reads CODE, not prose. Comments and string/char literals are
/// masked before matching, because the old substring test failed the build on a doc comment
/// or a message that merely quoted the forbidden shape (measured 2026-12-05). A raw string
/// literal is masked whole, so SQL text cannot leak a match either; an interpolated string's
/// holes are masked too — a raw rollback cannot be awaited inside one.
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

            var relative = Path.GetRelativePath(modules, file);
            foreach (var (line, text) in FindRawRollbacks(File.ReadAllText(file)))
                failures.Add($"{relative}:{line}: {text}");
        }

        Assert.True(failures.Count == 0,
            "A module called RollbackAsync directly (P6 spec 11) — use DbCleanup.RollbackQuietlyAsync so a "
            + "disposed transaction or cancelled token cannot replace the failure being cleaned up after:\n"
            + string.Join("\n", failures));
    }

    // ---- the scanner's own pins (spec 12 S1) ---------------------------------

    [Fact]
    public void a_real_raw_call_is_flagged()
    {
        var hits = FindRawRollbacks("await tx.RollbackAsync(ct);\n");

        var hit = Assert.Single(hits);
        Assert.Equal(1, hit.Line);
        Assert.Contains("RollbackAsync(ct)", hit.Text);
    }

    [Fact]
    public void comments_and_literals_cannot_trip_the_pin()
    {
        var source = string.Join('\n',
        [
            "// await tx.RollbackAsync(ct);",
            "/// <summary>never call tx.RollbackAsync(ct) directly</summary>",
            "/* await tx.RollbackAsync(ct); */",
            "var a = \"tx.RollbackAsync(ct)\";",
            "var b = @\"tx.RollbackAsync(ct)\";",
            "var c = $\"x {tx}\" + \"RollbackAsync(ct)\";",
            "var d = '\\'';",
            "await DbCleanup.RollbackQuietlyAsync(tx);   // the legal call",
        ]);

        Assert.Empty(FindRawRollbacks(source));
    }

    [Fact]
    public void a_raw_string_or_multiline_comment_does_not_swallow_the_code_after_it()
    {
        // a raw SQL block that *mentions* the shape, then a real call three lines later
        var raw = "var sql = \"\"\"\n-- tx.RollbackAsync(ct)\nSELECT 1;\n\"\"\";\nawait tx.RollbackAsync(ct);\n";
        var rawHit = Assert.Single(FindRawRollbacks(raw));
        Assert.Equal(5, rawHit.Line);

        // a verbatim string spanning lines must preserve the numbering after it
        var verbatim = "var v = @\"line one\ntx.RollbackAsync(ct)\nline three\";\nawait tx.RollbackAsync(ct);\n";
        var verbatimHit = Assert.Single(FindRawRollbacks(verbatim));
        Assert.Equal(4, verbatimHit.Line);

        // a block comment spanning lines must too
        var block = "/* start\ntx.RollbackAsync(ct)\n*/\nawait tx.RollbackAsync(ct);\n";
        var blockHit = Assert.Single(FindRawRollbacks(block));
        Assert.Equal(4, blockHit.Line);
    }

    // ---- the scanner --------------------------------------------------------

    /// <summary>
    /// Every <c>.RollbackAsync(</c> that survives masking, with the original line's text.
    /// Pure and testable — the tree walk above is the only file-system caller.
    /// </summary>
    internal static IReadOnlyList<(int Line, string Text)> FindRawRollbacks(string source)
    {
        var masked = MaskCommentsAndLiterals(source);
        var maskedLines = masked.Split('\n');
        var originalLines = source.Split('\n');
        var hits = new List<(int Line, string Text)>();

        for (var i = 0; i < maskedLines.Length; i++)
        {
            if (!maskedLines[i].Contains(".RollbackAsync(", StringComparison.Ordinal)) continue;
            hits.Add((i + 1, originalLines[i].Trim()));
        }

        return hits;
    }

    /// <summary>
    /// Replace comments and literals with spaces (newlines kept) so a substring match can
    /// only see executable code. Handles <c>//</c>, <c>/* */</c>, char literals, regular,
    /// verbatim and interpolated strings, and C# 11 raw strings (3+ quotes).
    /// </summary>
    private static string MaskCommentsAndLiterals(string source)
    {
        var masked = new StringBuilder(source);

        void Blank(int from, int to)
        {
            for (var k = from; k < to; k++)
                if (masked[k] is not ('\n' or '\r'))
                    masked[k] = ' ';
        }

        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            // line comment
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                var start = i;
                while (i < source.Length && source[i] != '\n') i++;
                Blank(start, i);
                continue;
            }

            // block comment
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var start = i;
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(i + 2, source.Length);
                Blank(start, i);
                continue;
            }

            // char literal
            if (c == '\'')
            {
                var start = i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\' && i + 1 < source.Length) { i += 2; continue; }
                    if (source[i] == '\'') { i++; break; }
                    i++;
                }
                Blank(start, i);
                continue;
            }

            // string-ish: optional $-dollars and @-verbatim prefix, then quotes
            if (c is '"' or '$' or '@')
            {
                var p = i;
                var verbatim = false;
                while (p < source.Length && source[p] is '$' or '@')
                {
                    if (source[p] == '@') verbatim = true;
                    p++;
                }

                if (p >= source.Length || source[p] != '"') { i++; continue; }

                var q = p;
                while (q < source.Length && source[q] == '"') q++;
                var quotes = q - p;
                var start = i;

                if (quotes >= 3)   // raw string literal: mask through the closing delimiter
                {
                    var end = q;
                    while (end < source.Length)
                    {
                        if (source[end] != '"') { end++; continue; }

                        var run = 0;
                        while (end + run < source.Length && source[end + run] == '"') run++;
                        if (run >= quotes) { end += quotes; break; }
                        end += run;
                    }
                    i = Math.Min(end, source.Length);
                    Blank(start, i);
                    continue;
                }

                if (quotes == 2)   // "" — an empty string, not a statement
                {
                    i = q;
                    Blank(start, i);
                    continue;
                }

                // quotes == 1 — regular, verbatim or interpolated string
                i = q;
                while (i < source.Length)
                {
                    if (verbatim && source[i] == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    if (!verbatim && source[i] == '\\' && i + 1 < source.Length) { i += 2; continue; }
                    if (!verbatim && source[i] == '"') { i++; break; }
                    i++;
                }
                Blank(start, i);
                continue;
            }

            i++;
        }

        return masked.ToString();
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
