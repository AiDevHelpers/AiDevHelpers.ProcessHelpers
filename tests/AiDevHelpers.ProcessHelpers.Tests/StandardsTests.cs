using System.Xml.Linq;
using Xunit;

namespace AiDevHelpers.ProcessHelpers.Tests;

/// <summary>
/// This repo's own standards: every project it owns declares Nullable and ImplicitUsings, and targets an allowed
/// framework. Nested repos (submodules) are skipped; they run their own copy of this test.
/// </summary>
public sealed class StandardsTests
{
    private static readonly string[] Allowed = ["net10.0"];

    /// <summary>Projects allowed to target .NET Framework 4.8, with the reason.</summary>
    private static readonly Dictionary<string, string> Net48Exceptions = new()
    {

    };

    [Fact]
    public void EveryOwnedProjectMeetsTheStandards()
    {
        var root = FindRoot();
        var errors = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
                     .Where(p => !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                         && !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                         && !InNestedRepo(root, p)))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var doc = XDocument.Load(file);
            var props = doc.Descendants("PropertyGroup").Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.Last().Value.Trim());
            if (!props.TryGetValue("Nullable", out var nullable) || nullable != "enable") errors.Add($"{rel}: Nullable is not enable");
            if (!props.TryGetValue("ImplicitUsings", out var iu) || iu != "enable") errors.Add($"{rel}: ImplicitUsings is not enable");

            var frameworks = (props.TryGetValue("TargetFrameworks", out var multi) ? multi : props.GetValueOrDefault("TargetFramework", string.Empty))
                .Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var tfm in frameworks)
            {
                if (Allowed.Contains(tfm) || (tfm == "net48" && Net48Exceptions.ContainsKey(rel))) continue;
                errors.Add($"{rel}: target {tfm} is not allowed");
            }
        }

        Assert.True(errors.Count == 0, "Standards errors:\n" + string.Join("\n", errors));
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AiDevHelpers.ProcessHelpers.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static bool InNestedRepo(string root, string file)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        while (dir is not null && dir.Length > rootFull.Length && dir.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(dir, ".git")) || Directory.Exists(Path.Combine(dir, ".git"))) return true;
            dir = Path.GetDirectoryName(dir);
        }

        return false;
    }
}
