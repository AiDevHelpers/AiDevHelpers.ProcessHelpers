using Xunit;

namespace AiDevHelpers.ProcessHelpers.Tests;

/// <summary>
/// The publish job runs on Windows, where <c>dotnet nuget push</c> only expands a wildcard when the path uses
/// backslashes. A forward slash makes it report "File does not exist".
/// </summary>
public sealed class PublishWorkflowTests
{
    [Fact]
    public void NugetPushWildcardUsesBackslashesOnly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AiDevHelpers.ProcessHelpers.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var push = Assert.Single(
            File.ReadLines(Path.Combine(dir.FullName, ".github", "workflows", "ci.yml")),
            line => line.Contains("dotnet nuget push", StringComparison.Ordinal));
        var package = push.Split('"')[1];

        Assert.EndsWith("*.nupkg", package, StringComparison.Ordinal);
        Assert.DoesNotContain('/', package);
    }
}
