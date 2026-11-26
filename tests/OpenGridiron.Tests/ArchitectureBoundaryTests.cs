// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Xml.Linq;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation;
using Xunit;

namespace OpenGridiron.Tests;

public sealed class ArchitectureBoundaryTests
{
    private static readonly Assembly[] CoreAssemblies =
    [
        typeof(BootstrapMetadata).Assembly,
        typeof(SimulationRuntimeInfo).Assembly,
        typeof(CliApplication).Assembly
    ];

    [Fact]
    public void CoreAssemblies_DoNotReferenceGodotOrGplClient()
    {
        foreach (Assembly assembly in CoreAssemblies)
        {
            AssemblyName[] references = assembly.GetReferencedAssemblies();
            foreach (AssemblyName reference in references)
            {
                string name = reference.Name ?? string.Empty;
                Assert.DoesNotContain("Godot", name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("OpenGridiron.Client", name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void CoreProjectFiles_DoNotReferenceGodotOrGplClient()
    {
        string repoRoot = FindRepoRoot();
        string[] coreProjects =
        [
            Path.Combine(repoRoot, "src", "OpenGridiron.Contracts", "OpenGridiron.Contracts.csproj"),
            Path.Combine(repoRoot, "src", "OpenGridiron.Simulation", "OpenGridiron.Simulation.csproj"),
            Path.Combine(repoRoot, "src", "OpenGridiron.Cli", "OpenGridiron.Cli.csproj")
        ];

        foreach (string projectPath in coreProjects)
        {
            Assert.True(File.Exists(projectPath), $"Expected project file at {projectPath}");
            XDocument doc = XDocument.Load(projectPath);

            string? sdk = doc.Root?.Attribute("Sdk")?.Value;
            Assert.NotNull(sdk);
            Assert.DoesNotContain("Godot", sdk, StringComparison.OrdinalIgnoreCase);

            IEnumerable<string> includes = doc
                .Descendants()
                .Where(static e => e.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(static e => e.Attribute("Include")?.Value ?? string.Empty);

            foreach (string include in includes)
            {
                Assert.DoesNotContain("Godot", include, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("OpenGridiron.Client", include, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenGridiron.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing OpenGridiron.sln.");
    }
}
