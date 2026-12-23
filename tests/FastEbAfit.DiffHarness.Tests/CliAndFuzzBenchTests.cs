#nullable enable

using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace FastEbAfit.DiffHarness.Tests;

public sealed class CliAndFuzzBenchTests : IDisposable
{
    private readonly string _tempDir;

    public CliAndFuzzBenchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FastEbAfit_DiffHarnessCli_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static string SamplePath(string fileName) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "FastEbAfit.DiffHarness", "samples", fileName));

    [Theory]
    [InlineData()]
    [InlineData("--input", "a.json", "--fuzz", "10")]
    [InlineData("--input", "a.json", "--seed", "123")]
    [InlineData("--input", "a.json", "--fuzz-profile", "reals")]
    [InlineData("--fuzz", "10", "--format", "json")]
    [InlineData("--fuzz", "0")]
    [InlineData("--fuzz", "10", "--bench-iters", "5")]
    [InlineData("--fuzz", "10", "--max-layout-diffs", "5")]
    [InlineData("--fuzz", "10", "--skip-ref-over", "100", "--no-ref-limit")]
    [InlineData("--fuzz", "10", "--fuzz", "20")]
    [InlineData("--unknown-flag")]
    [InlineData("positional")]
    [InlineData("--help", "--version")]
    [InlineData("--input", "same.json", "--out", "same.json")]
    [InlineData("--input", "--bench")]
    [InlineData("--fuzz", "1", "--out", "--bench")]
    [InlineData("--fuzz", "1", "--fuzz-profile", "homogeneous", "--max-units", "1")]
    public void InvalidOrConflictingCliFlags_ReturnExitCode2(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(args, stdout, stderr);
        Assert.Equal(ExitCodes.InputOrCliError, code);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    [Fact]
    public void HelpAndVersion_ReturnExitCode0()
    {
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            Assert.Equal(ExitCodes.Success, HarnessApp.Run(["--help"], stdout, stderr));
            Assert.Contains("--fuzz", stdout.ToString());
        }

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            Assert.Equal(ExitCodes.Success, HarnessApp.Run(["--version"], stdout, stderr));
            Assert.Contains("FastEbAfit.DiffHarness", stdout.ToString());
        }
    }

    [Fact]
    public void FuzzMode_WithFixedSeed_IsDeterministicAndSerializesExactVolumesAsStrings()
    {
        string out1 = Path.Combine(_tempDir, "fuzz1.json");
        string out2 = Path.Combine(_tempDir, "fuzz2.json");

        using (var s1 = new StringWriter())
        using (var e1 = new StringWriter())
        {
            int c1 = HarnessApp.Run(
                ["--fuzz", "25", "--seed", "12345", "--fuzz-profile", "small-int", "--allow-volume-loss", "--dump-layout-diffs", "--out", out1],
                s1, e1);
            Assert.Equal(ExitCodes.Success, c1);
        }

        using (var s2 = new StringWriter())
        using (var e2 = new StringWriter())
        {
            int c2 = HarnessApp.Run(
                ["--fuzz", "25", "--seed", "12345", "--fuzz-profile", "small-int", "--allow-volume-loss", "--dump-layout-diffs", "--out", out2],
                s2, e2);
            Assert.Equal(ExitCodes.Success, c2);
        }

        using var d1 = JsonDocument.Parse(File.ReadAllText(out1));
        using var d2 = JsonDocument.Parse(File.ReadAllText(out2));

        Assert.Equal("1.0", d1.RootElement.GetProperty("schemaVersion").GetString());
        Assert.Equal(25, d1.RootElement.GetProperty("summary").GetProperty("totalCases").GetInt32());

        // Exact volumes must be JSON strings (never BigInteger default object!)
        var firstCase = d1.RootElement.GetProperty("cases")[0];
        Assert.Equal(JsonValueKind.String, firstCase.GetProperty("fastExactVolume").ValueKind);

        // Deterministic case-by-case match
        Assert.Equal(
            d1.RootElement.GetProperty("cases").GetRawText(),
            d2.RootElement.GetProperty("cases").GetRawText());
    }

    [Fact]
    public void ReplayableFailure_FromInterleavedCase_LoadsBackThroughInputFlag()
    {
        string inputPath = Path.Combine(_tempDir, "interleaved.json");
        string reportPath = Path.Combine(_tempDir, "report.json");
        string replayPath = Path.Combine(_tempDir, "replay.json");

        File.WriteAllText(inputPath, """
        {
          "name": "InterleavedReplay",
          "container": { "length": 11, "width": 5, "height": 11 },
          "items": [
            { "id": 1, "dim1": 3, "dim2": 5, "dim3": 6, "quantity": 1 },
            { "id": 2, "dim1": 4, "dim2": 6, "dim3": 4, "quantity": 1 },
            { "id": 1, "dim1": 3, "dim2": 5, "dim3": 6, "quantity": 3 }
          ]
        }
        """);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = HarnessApp.Run(["--input", inputPath, "--out", reportPath], stdout, stderr);
            Assert.Equal(ExitCodes.VolumeRegression, code);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        var failure = doc.RootElement.GetProperty("replayableFailures")[0];

        // Feed the exported replayableFailures[0] JSON VERBATIM (no property stripping!) directly back to --input.
        File.WriteAllText(replayPath, failure.GetRawText());

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int replayCode = HarnessApp.Run(["--input", replayPath], stdout, stderr);
            Assert.Equal(ExitCodes.VolumeRegression, replayCode);
            Assert.Contains("360", stdout.ToString());
            Assert.Contains("366", stdout.ToString());
        }
    }

    [Fact]
    public void BenchMode_EligibilityAndIndependentAdapterAggregation()
    {
        // Skyline has 0 comparable cases (RefInvalid): headline speedups must be null!
        string skylineOut = Path.Combine(_tempDir, "skyline-bench.json");
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = HarnessApp.Run(
                ["--input", SamplePath("skyline-overlap-repro.json"), "--bench", "--bench-iters", "3", "--out", skylineOut],
                stdout, stderr);
            Assert.Equal(ExitCodes.Success, code);
        }

        using (var doc = JsonDocument.Parse(File.ReadAllText(skylineOut)))
        {
            var sum = doc.RootElement.GetProperty("summary");
            Assert.Equal(0, sum.GetProperty("benchComparableCaseCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, sum.GetProperty("benchTotalSpeedupPackVsRef").ValueKind);
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("cases")[0].GetProperty("benchmark").GetProperty("speedupPackVsRef").ValueKind);
        }

        // mixed-orders.json has 4 comparable cases + 1 constrained: both Pack and Adapter aggregate speedups must be computed over the 4 comparable cases!
        string mixedOut = Path.Combine(_tempDir, "mixed-bench.json");
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = HarnessApp.Run(
                ["--input", SamplePath("mixed-orders.json"), "--bench", "--bench-iters", "3", "--out", mixedOut],
                stdout, stderr);
            Assert.Equal(ExitCodes.Success, code);
        }

        using (var doc = JsonDocument.Parse(File.ReadAllText(mixedOut)))
        {
            var sum = doc.RootElement.GetProperty("summary");
            Assert.Equal(4, sum.GetProperty("benchComparableCaseCount").GetInt32());
            Assert.Equal(4, sum.GetProperty("benchAdapterComparableCaseCount").GetInt32());
            Assert.True(sum.GetProperty("benchTotalSpeedupPackVsRef").GetDouble() > 0.0);
            Assert.True(sum.GetProperty("benchTotalSpeedupAdapterVsRef").GetDouble() > 0.0);

            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                if (c.GetProperty("name").GetString() == "ConstrainedUprightAndFixed")
                {
                    Assert.Equal(JsonValueKind.Null, c.GetProperty("benchmark").GetProperty("speedupPackVsRef").ValueKind);
                }
            }
        }
    }

    [Fact]
    public void OutPathExistingDirectory_ReturnsExitCode2AndPrintsMarkdownFirst()
    {
        string existingDir = Path.Combine(_tempDir, "out_is_dir");
        Directory.CreateDirectory(existingDir);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(["--input", SamplePath("skyline-overlap-repro.json"), "--out", existingDir], stdout, stderr);
        Assert.Equal(ExitCodes.InputOrCliError, code);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    [Fact]
    public void ConsoleAndStderr_SanitizeC1BidiAndNewlineControls()
    {
        string inputPath = Path.Combine(_tempDir, "ctrl2.json");
        File.WriteAllText(inputPath, "{\"name\":\"A\\u009b31mB\\u202eC\\u2028D\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":2,\"dim2\":2,\"dim3\":2,\"quantity\":1}]}");

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = HarnessApp.Run(["--input", inputPath], stdout, stderr);
            Assert.Equal(ExitCodes.Success, code);
            string output = stdout.ToString();
            Assert.DoesNotContain("\u009b", output, StringComparison.Ordinal);
            Assert.DoesNotContain("\u202e", output, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2028", output, StringComparison.Ordinal);
        }

        // Stderr multiline seed injection
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = HarnessApp.Run(["--fuzz", "1", "--seed", "a\nb"], stdout, stderr);
            Assert.Equal(ExitCodes.InputOrCliError, code);
            string err = stderr.ToString().TrimEnd('\r', '\n');
            Assert.DoesNotContain("\n", err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DeriveTrialSeed_IsNonNegativeAndCollisionFreeAcross100kTrials_AndMaxLayoutDiffsCapWorks()
    {
        var seen = new System.Collections.Generic.HashSet<int>(100_000);
        for (int i = 0; i < 100_000; i++)
        {
            int seed = FuzzGenerator.DeriveTrialSeed(CliOptions.DefaultSeed, i);
            Assert.True(seed >= 0);
            Assert.True(seen.Add(seed), $"Collision at trial {i} with seed {seed}");
        }

        string outPath = Path.Combine(_tempDir, "capped-diffs.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(
            ["--fuzz", "40", "--seed", "20261219", "--allow-volume-loss", "--dump-layout-diffs", "--max-layout-diffs", "1", "--out", outPath],
            stdout, stderr);
        Assert.Equal(ExitCodes.Success, code);
        using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
        Assert.True(doc.RootElement.GetProperty("layoutDiffSamples").GetArrayLength() <= 1);
    }

    [Fact]
    public void BenchMode_SmokeTest_ProducesValidNonNegativeMetrics()
    {
        string outPath = Path.Combine(_tempDir, "bench-report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int code = HarnessApp.Run(
            ["--input", SamplePath("skyline-overlap-repro.json"), "--bench", "--bench-iters", "3", "--out", outPath],
            stdout, stderr);

        Assert.Equal(ExitCodes.Success, code);
        using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
        var bench = doc.RootElement.GetProperty("cases")[0].GetProperty("benchmark");
        Assert.True(bench.GetProperty("fastPackMedianMs").GetDouble() >= 0.0);
        Assert.True(bench.GetProperty("fastCountOnlyMedianMs").GetDouble() >= 0.0);
        Assert.True(bench.GetProperty("refMedianMs").GetDouble() >= 0.0);
        Assert.True(bench.GetProperty("fastPackMinAllocBytes").GetInt64() >= 0);
    }

    [Fact]
    public void ConsoleOutput_SanitizesControlCharactersInCaseName()
    {
        string inputPath = Path.Combine(_tempDir, "ctrl.json");
        File.WriteAllText(inputPath, "{\"name\":\"Bad\\u001b[31mName\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":2,\"dim2\":2,\"dim3\":2,\"quantity\":1}]}");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(["--input", inputPath], stdout, stderr);
        Assert.Equal(ExitCodes.Success, code);
        string output = stdout.ToString();
        Assert.DoesNotContain("\u001b", output, StringComparison.Ordinal);
        Assert.Contains("Bad?[31mName", output, StringComparison.Ordinal);
    }

    [Fact]
    public void BundledSyntheticCartonCorpus_ZeroFastFailuresAndReproducesRefViolations()
    {
        string outPath = Path.Combine(_tempDir, "synthetic-corpus-report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int code = HarnessApp.Run(
            ["--input", SamplePath("anonymized-ecommerce-orders.json"), "--out", outPath],
            stdout, stderr);

        Assert.Equal(ExitCodes.Success, code);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), $"Unexpected stderr: {stderr}");

        using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
        var summary = doc.RootElement.GetProperty("summary");
        Assert.Equal(720, summary.GetProperty("totalCases").GetInt32());
        Assert.Equal(718, summary.GetProperty("comparableCases").GetInt32());
        Assert.Equal(0, summary.GetProperty("fastHardFailures").GetInt32());
        Assert.Equal(0, summary.GetProperty("fastVolumeLosses").GetInt32());
        Assert.Equal(0, summary.GetProperty("fastFewerCountAtEqualVolume").GetInt32());
        Assert.Equal(2, summary.GetProperty("refInvalidTotal").GetInt32());
        Assert.Equal(0, summary.GetProperty("refExceptionTotal").GetInt32());

        bool foundRefInvalid503 = false;
        bool foundRefInvalid674 = false;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            string? name = c.GetProperty("name").GetString();
            if (name == "SyntheticOrder_0503")
            {
                foundRefInvalid503 = true;
                Assert.Equal("Valid", c.GetProperty("fastStatus").GetString());
                Assert.Equal("InvalidGeometry", c.GetProperty("referenceStatus").GetString());
                Assert.Equal("NotComparableRefInvalid", c.GetProperty("outcome").GetString());
            }
            else if (name == "SyntheticOrder_0674")
            {
                foundRefInvalid674 = true;
                Assert.Equal("Valid", c.GetProperty("fastStatus").GetString());
                Assert.Equal("InvalidGeometry", c.GetProperty("referenceStatus").GetString());
                Assert.Equal("NotComparableRefInvalid", c.GetProperty("outcome").GetString());
            }
        }

        Assert.True(foundRefInvalid503, "Expected SyntheticOrder_0503 ref-invalid case in report.");
        Assert.True(foundRefInvalid674, "Expected SyntheticOrder_0674 ref-invalid case in report.");
    }
}
