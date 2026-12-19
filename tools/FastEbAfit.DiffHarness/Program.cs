#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using CromulentBisgetti.ContainerPacking.Algorithms;

namespace FastEbAfit.DiffHarness;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // No attached console handle (safe to ignore)
        }
        catch (NotSupportedException)
        {
            // Non-changeable output stream (safe to ignore)
        }

        return HarnessApp.Run(args, Console.Out, Console.Error);
    }
}

internal static class HarnessApp
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            CliOptions options = CliOptions.Parse(args);

            if (options.ShowHelp)
            {
                stdout.WriteLine(CliOptions.HelpText);
                return ExitCodes.Success;
            }

            if (options.ShowVersion)
            {
                string toolVer = GetVersion(typeof(HarnessApp).Assembly);
                string fastVer = GetVersion(typeof(FastEbAfitPacker).Assembly);
                string refVer = GetVersion(typeof(EB_AFIT).Assembly);
                stdout.WriteLine($"FastEbAfit.DiffHarness {toolVer} (FastEbAfit {fastVer}, CromulentBisgetti.ContainerPacking {refVer})");
                return ExitCodes.Success;
            }

            // Load / generate cases BEFORE preparing output directories so invalid inputs leave disk untouched.
            List<OrderCase> cases;
            if (options.InputPath != null)
            {
                cases = CaseLoader.LoadFromFile(options.InputPath, options.Format, options.MaxUnits);
            }
            else
            {
                int count = options.FuzzCount!.Value;
                cases = new List<OrderCase>(count);
                for (int i = 0; i < count; i++)
                {
                    OrderCase generated = FuzzGenerator.GenerateCase(options.Seed, i, options.FuzzProfile);
                    if (generated.TotalExpandedUnits > options.MaxUnits)
                    {
                        throw new DatasetLoadException(
                            $"Generated fuzz case '{generated.Name}' ({generated.TotalExpandedUnits} units) exceeds '--max-units {options.MaxUnits}'. " +
                            "Raise '--max-units' or choose a smaller fuzz profile.");
                    }
                    cases.Add(generated);
                }
            }

            // Probe output path writability before running potentially long fuzz/bench jobs.
            if (options.OutPath != null)
            {
                try
                {
                    ReportWriter.ValidateAndPrepareOutputPath(options.OutPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    stderr.WriteLine($"Error: cannot write to output path '{ExactMath.SanitizeConsoleText(options.OutPath)}': {ExactMath.SanitizeConsoleText(ex.Message)}");
                    return ExitCodes.InputOrCliError;
                }
            }

            HarnessReport report = ComparisonRunner.Execute(options, cases);

            // Always print the Markdown report first so a write failure never hides the run verdict.
            ReportWriter.WriteMarkdown(report, options, stdout);

            if (options.OutPath != null)
            {
                try
                {
                    ReportWriter.WriteJsonAtomic(options.OutPath, report);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    stderr.WriteLine($"Error: failed writing report to '{ExactMath.SanitizeConsoleText(options.OutPath)}': {ExactMath.SanitizeConsoleText(ex.Message)}");
                    return report.ExitCode != ExitCodes.Success ? report.ExitCode : ExitCodes.InputOrCliError;
                }
            }

            return report.ExitCode;
        }
        catch (CliParseException ex)
        {
            stderr.WriteLine($"Error: {ExactMath.SanitizeConsoleText(ex.Message)}");
            return ExitCodes.InputOrCliError;
        }
        catch (DatasetLoadException ex)
        {
            stderr.WriteLine($"Error: {ExactMath.SanitizeConsoleText(ex.Message)}");
            return ExitCodes.InputOrCliError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"I/O error: {ExactMath.SanitizeConsoleText(ex.Message)}");
            return ExitCodes.InputOrCliError;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"[internal error] {ex.GetType().Name}: {ExactMath.SanitizeConsoleText(ex.Message)}");
            return ExitCodes.InternalError;
        }
    }

    private static string GetVersion(Assembly asm)
    {
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            int plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }
        return asm.GetName().Version?.ToString() ?? "unknown";
    }
}
