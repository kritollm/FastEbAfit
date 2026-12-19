#nullable enable

using System;
using System.IO;
using System.Text;
using Xunit;

namespace FastEbAfit.DiffHarness.Tests;

public sealed class CaseLoaderTests : IDisposable
{
    private readonly string _tempDir;

    public CaseLoaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FastEbAfit_DiffHarnessTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void LoadJson_WrapperArrayAndSingleCaseShapes_ParseCorrectly()
    {
        const string wrapper = """
        {
          "cases": [
            {
              "name": "C1",
              "container": { "length": 10, "width": 5, "height": 4 },
              "items": [
                { "id": 1, "dim1": 2.5, "dim2": 3, "dim3": 1, "quantity": 2 },
                { "id": 2, "dim1": 4, "dim2": 2, "dim3": 2, "quantity": 1, "allowedOrientations": "Dim1X_Dim3Z_Dim2Y|Dim3X_Dim1Z_Dim2Y" }
              ]
            }
          ]
        }
        """;

        var c1 = Assert.Single(CaseLoader.LoadJson(wrapper, 1000));
        Assert.Equal("C1", c1.Name);
        Assert.Equal(1, c1.Container.Id);
        Assert.Equal(3, c1.TotalExpandedUnits);
        Assert.True(c1.HasOrientationConstraints);
        Assert.Equal(ItemOrientations.All, c1.Items[0].AllowedOrientations);
        Assert.Equal(ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim1Z_Dim2Y, c1.Items[1].AllowedOrientations);

        const string array = """
        [
          {
            "name": "A1",
            "container": { "id": 9, "length": 10, "width": 10, "height": 10 },
            "items": [
              { "id": 1, "dim1": 5, "dim2": 5, "dim3": 5, "quantity": 1, "allowedOrientations": "uprightonly" }
            ]
          },
          {
            "name": "A2",
            "container": { "length": 8, "width": 8, "height": 8 },
            "items": [
              { "id": 2, "dim1": 2, "dim2": 2, "dim3": 2, "quantity": 3, "allowedOrientations": "Fixed, Dim2X_Dim1Z_Dim3Y" }
            ]
          }
        ]
        """;

        var arrCases = CaseLoader.LoadJson(array, 1000);
        Assert.Equal(2, arrCases.Count);
        Assert.Equal(9, arrCases[0].Container.Id);
        Assert.Equal(ItemOrientations.UprightOnly, arrCases[0].Items[0].AllowedOrientations);
        Assert.Equal(2, arrCases[1].Container.Id);
        Assert.Equal(ItemOrientations.UprightOnly, arrCases[1].Items[0].AllowedOrientations);

        const string single = """
        {
          "name": "Single",
          "container": { "length": 14, "width": 5, "height": 1 },
          "items": [
            { "id": 1, "dim1": 6, "dim2": 5, "dim3": 1, "quantity": 1, "allowedOrientations": "None" }
          ]
        }
        """;

        var singleCase = Assert.Single(CaseLoader.LoadJson(single, 1000));
        Assert.Equal(ItemOrientations.None, singleCase.Items[0].AllowedOrientations);
        Assert.True(singleCase.HasOrientationConstraints);
    }

    [Fact]
    public void LoadJson_PreservesDuplicateInterleavedRowsWithoutMerging()
    {
        const string json = """
        {
          "name": "Interleaved",
          "container": { "length": 11, "width": 5, "height": 11 },
          "items": [
            { "id": 1, "dim1": 3, "dim2": 5, "dim3": 6, "quantity": 1 },
            { "id": 2, "dim1": 4, "dim2": 6, "dim3": 4, "quantity": 1 },
            { "id": 1, "dim1": 3, "dim2": 5, "dim3": 6, "quantity": 3 }
          ]
        }
        """;

        var c = Assert.Single(CaseLoader.LoadJson(json, 1000));
        Assert.Equal(3, c.Items.Count);
        Assert.Equal(1, c.Items[0].Id);
        Assert.Equal(1, c.Items[0].Quantity);
        Assert.Equal(2, c.Items[1].Id);
        Assert.Equal(1, c.Items[2].Id);
        Assert.Equal(3, c.Items[2].Quantity);
        Assert.Equal(5, c.TotalExpandedUnits);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ invalid json")]
    [InlineData("{\"cases\":[]}")]
    [InlineData("{\"cases\":[],\"container\":{\"length\":1,\"width\":1,\"height\":1}}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":1,\"width\":1,\"height\":1},\"items\":[],\"extra\":1}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1,\"allowedOrientation\":\"Fixed\"}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10,\"Length\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":0,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":-1,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":0}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1.00000000000000000000000000001,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1e-29,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1,\"allowedOrientations\":\"64\"}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1,\"allowedOrientations\":\"Sideways\"}]}")]
    [InlineData("{\"name\":\"X\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1,\"allowedOrientations\":\"None|Fixed\"}]}")]
    [InlineData("{\"cases\":[{\"name\":\"Dup\",\"container\":{\"length\":5,\"width\":5,\"height\":5},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1}]},{\"name\":\"Dup\",\"container\":{\"length\":5,\"width\":5,\"height\":5},\"items\":[{\"id\":1,\"dim1\":1,\"dim2\":1,\"dim3\":1,\"quantity\":1}]}]}")]
    public void LoadJson_InvalidInputs_ThrowDatasetLoadException(string json)
    {
        Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadJson(json, 1000));
    }

    [Fact]
    public void LoadJson_ExceedingMaxUnits_ThrowsDatasetLoadException()
    {
        const string json = """
        {
          "name": "Huge",
          "container": { "length": 100, "width": 100, "height": 100 },
          "items": [ { "id": 1, "dim1": 1, "dim2": 1, "dim3": 1, "quantity": 2147483647 } ]
        }
        """;

        var ex = Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadJson(json, 1000));
        Assert.Contains("--max-units", ex.Message);
    }

    [Fact]
    public void LoadFromFile_Utf8BomAndUtf16Le_ParseCorrectly()
    {
        const string json = """
        {
          "name": "EncTest",
          "container": { "length": 10, "width": 10, "height": 10 },
          "items": [ { "id": 1, "dim1": 5, "dim2": 5, "dim3": 5, "quantity": 2 } ]
        }
        """;

        string utf8BomPath = Path.Combine(_tempDir, "utf8bom.json");
        File.WriteAllText(utf8BomPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("EncTest", Assert.Single(CaseLoader.LoadFromFile(utf8BomPath, InputFormat.Auto, 100)).Name);

        string utf16Path = Path.Combine(_tempDir, "utf16.json");
        File.WriteAllText(utf16Path, json, Encoding.Unicode);
        Assert.Equal("EncTest", Assert.Single(CaseLoader.LoadFromFile(utf16Path, InputFormat.Auto, 100)).Name);
    }

    [Fact]
    public void LoadCsv_Rfc4180QuotingInterleavedRowsAndOptionalColumns_ParseCorrectly()
    {
        const string csv =
            "CaseId,ContainerId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity,AllowedOrientations\r\n" +
            "\"Order, \"\"A\"\"\",42,11,5,11,1,3,5,6,1,All\r\n" +
            "\"Order\nB\",99,10,10,10,10,2,2,2,3,UprightOnly\r\n" +
            "\"Order, \"\"A\"\"\",42,11,5,11,2,4,6,4,1,\r\n" +
            "\"Order, \"\"A\"\"\",42,11,5,11,1,3,5,6,3,Fixed\r\n";

        using var sr = new StringReader(csv);
        var cases = CaseLoader.LoadCsv(sr, 1000);

        Assert.Equal(2, cases.Count);
        Assert.Equal("Order, \"A\"", cases[0].Name);
        Assert.Equal(42, cases[0].Container.Id);
        Assert.Equal(3, cases[0].Items.Count);
        Assert.Equal(1, cases[0].Items[0].Id);
        Assert.Equal(2, cases[0].Items[1].Id);
        Assert.Equal(ItemOrientations.All, cases[0].Items[1].AllowedOrientations);
        Assert.Equal(1, cases[0].Items[2].Id);
        Assert.Equal(3, cases[0].Items[2].Quantity);
        Assert.Equal(ItemOrientations.Fixed, cases[0].Items[2].AllowedOrientations);
        Assert.True(cases[0].HasOrientationConstraints);

        Assert.Equal("Order\nB", cases[1].Name);
        Assert.Equal(99, cases[1].Container.Id);
    }

    [Fact]
    public void LoadCsv_SemicolonDelimiterAndCommaDecimal_GiveClearErrors()
    {
        const string semi = "CaseId;ContainerL;ContainerW;ContainerH;ItemId;Dim1;Dim2;Dim3;Quantity\nC1;10;10;10;1;2;2;2;1\n";
        using (var sr = new StringReader(semi))
        {
            var ex = Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadCsv(sr, 1000));
            Assert.Contains("';'", ex.Message);
        }

        // Regression: decimal.Parse("1,5", InvariantCulture) returns 15 if NumberStyles allows thousands!
        const string commaDecimal = "CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,10,10,10,1,\"1,5\",2,2,1\n";
        using (var sr = new StringReader(commaDecimal))
        {
            var ex = Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadCsv(sr, 1000));
            Assert.Contains("comma", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\n")]
    [InlineData("CaseId,ContainerL,ContainerW,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,10,10,1,2,2,2,1\n")]
    [InlineData("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity,UnknownCol\nC1,10,10,10,1,2,2,2,1,x\n")]
    [InlineData("CaseId,ContainerL,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,10,10,10,10,1,2,2,2,1\n")]
    [InlineData("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,10,10,10,1,2,2,2\n")]
    [InlineData("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,10,10,10,1,2,2,2,1\nC1,12,10,10,2,2,2,2,1\n")]
    [InlineData("CaseId,ContainerId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\nC1,1,10,10,10,1,2,2,2,1\nC1,2,10,10,10,2,2,2,2,1\n")]
    [InlineData("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\n\"unterminated,10,10,10,1,2,2,2,1\n")]
    public void LoadCsv_InvalidInputs_ThrowDatasetLoadException(string csv)
    {
        using var sr = new StringReader(csv);
        Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadCsv(sr, 1000));
    }

    [Fact]
    public void LoadFromFile_MissingFile_ThrowsDatasetLoadException()
    {
        string missing = Path.Combine(_tempDir, "does-not-exist.json");
        Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadFromFile(missing, InputFormat.Auto, 1000));
    }

    [Fact]
    public void ExactMath_RoundTripDecimalAndExactVolumeFormatting()
    {
        Assert.True(ExactMath.TryParseExactDecimal("1e-28", out decimal tiny, out _));
        Assert.Equal(0.0000000000000000000000000001m, tiny);

        Assert.False(ExactMath.TryParseExactDecimal("1e-29", out _, out _));
        Assert.False(ExactMath.TryParseExactDecimal("1.00000000000000000000000000001", out _, out _));
        Assert.False(ExactMath.TryParseExactDecimal("1,5", out _, out _));
        Assert.True(ExactMath.TryParseExactDecimal("1.0000000000000000000000000000", out decimal exactOne, out _));
        Assert.Equal(1m, exactOne);

        var vol84 = ExactMath.ExactVolume84(0.00000000000000000001m, 0.0000000001m, 1m);
        Assert.Equal("0.000000000000000000000000000001", ExactMath.FormatExactVolume84(vol84));
        Assert.Equal("366", ExactMath.FormatExactVolume84(ExactMath.ExactVolume84(6m, 61m, 1m)));
    }

    [Fact]
    public void ExactMath_BoundaryLiteralsAndAllSixOrientationMappings()
    {
        Assert.True(ExactMath.TryParseExactDecimal("79228162514264337593543950335", out decimal maxD, out _));
        Assert.Equal(decimal.MaxValue, maxD);
        Assert.True(ExactMath.TryParseExactDecimal("7.9228162514264337593543950335e28", out decimal maxSci, out _));
        Assert.Equal(decimal.MaxValue, maxSci);
        Assert.True(ExactMath.TryParseExactDecimal("10e-29", out decimal tenE29, out _));
        Assert.Equal(0.0000000000000000000000000001m, tenE29);
        Assert.True(ExactMath.TryParseExactDecimal("-0.0", out decimal negZero, out _));
        Assert.Equal(0m, negZero);
        Assert.False(ExactMath.TryParseExactDecimal(new string('9', 201), out _, out _));

        // Exhaustive table check for all 6 orthogonal orientation flags on asymmetric dims (2, 3, 5)
        (ItemOrientations Flag, decimal PX, decimal PY, decimal PZ)[] table =
        [
            (ItemOrientations.Dim1X_Dim2Z_Dim3Y, 2m, 5m, 3m),
            (ItemOrientations.Dim2X_Dim1Z_Dim3Y, 3m, 5m, 2m),
            (ItemOrientations.Dim1X_Dim3Z_Dim2Y, 2m, 3m, 5m),
            (ItemOrientations.Dim3X_Dim1Z_Dim2Y, 5m, 3m, 2m),
            (ItemOrientations.Dim2X_Dim3Z_Dim1Y, 3m, 2m, 5m),
            (ItemOrientations.Dim3X_Dim2Z_Dim1Y, 5m, 2m, 3m)
        ];

        foreach (var expected in table)
        {
            foreach (var candidate in table)
            {
                bool allowed = ExactMath.IsOrientationAllowedExact(
                    ExactMath.ToExact28(2m), ExactMath.ToExact28(3m), ExactMath.ToExact28(5m),
                    ExactMath.ToExact28(candidate.PX), ExactMath.ToExact28(candidate.PY), ExactMath.ToExact28(candidate.PZ),
                    expected.Flag);
                Assert.Equal(expected.Flag == candidate.Flag, allowed);
            }
        }
    }

    [Fact]
    public void LoadCsv_PreservesWhitespaceDistinctCaseIds()
    {
        const string csv =
            "CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\n" +
            "\"A\",10,10,10,1,10,10,10,1\n" +
            "\"A \",10,10,10,2,10,10,10,1\n";

        using var sr = new StringReader(csv);
        var cases = CaseLoader.LoadCsv(sr, 100);
        Assert.Equal(2, cases.Count);
        Assert.Equal("A", cases[0].Name);
        Assert.Equal("A ", cases[1].Name);
    }

    [Fact]
    public void LoadFromFile_CsvBomUtf16AndInvalidUtf8_HandledStrictly()
    {
        const string csv =
            "CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\n" +
            "C1,10,10,10,1,2,2,2,1\n";

        string utf8Bom = Path.Combine(_tempDir, "bom.csv");
        File.WriteAllText(utf8Bom, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("C1", Assert.Single(CaseLoader.LoadFromFile(utf8Bom, InputFormat.Auto, 100)).Name);

        string utf16 = Path.Combine(_tempDir, "u16.csv");
        File.WriteAllText(utf16, csv, Encoding.Unicode);
        Assert.Equal("C1", Assert.Single(CaseLoader.LoadFromFile(utf16, InputFormat.Auto, 100)).Name);

        // Invalid UTF-8 bytes must throw DatasetLoadException instead of silently decoding as U+FFFD
        string badUtf8 = Path.Combine(_tempDir, "bad.csv");
        byte[] prefix = Encoding.UTF8.GetBytes("CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity\n");
        byte[] badRow = [0xFF, 0xFE, (byte)',', (byte)'1', (byte)'0', (byte)',', (byte)'1', (byte)'0', (byte)',', (byte)'1', (byte)'0', (byte)',', (byte)'1', (byte)',', (byte)'2', (byte)',', (byte)'2', (byte)',', (byte)'2', (byte)',', (byte)'1', (byte)'\n'];
        File.WriteAllBytes(badUtf8, [.. prefix, .. badRow]);
        Assert.Throws<DatasetLoadException>(() => CaseLoader.LoadFromFile(badUtf8, InputFormat.Auto, 100));
    }

    [Fact]
    public void LoadJson_UnpairedUnicodeSurrogate_ReturnsExit2NotExit4()
    {
        string path = Path.Combine(_tempDir, "surrogate.json");
        File.WriteAllText(path, "{\"name\":\"\\uD800\",\"container\":{\"length\":10,\"width\":10,\"height\":10},\"items\":[{\"id\":1,\"dim1\":2,\"dim2\":2,\"dim3\":2,\"quantity\":1}]}");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(["--input", path], stdout, stderr);
        Assert.Equal(ExitCodes.InputOrCliError, code);
    }
}
