using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace DotnetUnused.Core;

/// <summary>
/// Responsible for loading .sln or .csproj files using MSBuildWorkspace
/// </summary>
internal static class SolutionLoader
{
    private static bool _msbuildRegistered;

    public static void EnsureMSBuildRegistered()
    {
        if (!_msbuildRegistered)
        {
            var minVersion = new Version(8, 0); // we build against .NET 8.0, so require at least MSBuild from .NET 8.0
            // Query for available MSBuild instances
            var instance = MSBuildLocator.QueryVisualStudioInstances(new VisualStudioInstanceQueryOptions
                {
                    DiscoveryTypes = DiscoveryType.DotNetSdk, // only support .NET SDK MSBuild, not Visual Studio MSBuild
                    AllowAllRuntimeVersions = true, // allow other SDK versions than 8.0
                })
                // Prefer the latest .NET SDK larger than 8.0
                .Where(i => i.Version >= minVersion)
                .OrderByDescending(i => i.Version)
                .FirstOrDefault();

            if (instance != null)
            {
                MSBuildLocator.RegisterInstance(instance);
            }
            else
            {
                // Fallback to default
                MSBuildLocator.RegisterDefaults();
            }

            _msbuildRegistered = true;
        }
    }

    /// <summary>
    /// Loads a solution or project file
    /// </summary>
    public static async Task<Solution> LoadAsync(
        string path,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        EnsureMSBuildRegistered();

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        var workspace = MSBuildWorkspace.Create();

        // Subscribe to workspace failures using the recommended API
        workspace.RegisterWorkspaceFailedHandler(args =>
        {
            if (args.Diagnostic.Kind == WorkspaceDiagnosticKind.Warning)
            {
                progress?.Report($"Warning: {args.Diagnostic.Message}");
            }
            else
            {
                progress?.Report($"Error: {args.Diagnostic.Message}");
            }
        });

        Solution solution;

        // Subscribe to project load progress and report to parent progress
        Progress<ProjectLoadProgress>? projectProgress = null;
        if (progress is not null)
        {
            projectProgress = new Progress<ProjectLoadProgress>(progressInfo =>
            {
                if (progressInfo.Operation == ProjectLoadOperation.Build)
                {
                    progress.Report($"{progressInfo.Operation} {progressInfo.FilePath} ({progressInfo.ElapsedTime.TotalSeconds:F3}s)");
                }
            });
        }

        if (path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report($"Loading solution: {path}");
            solution = await workspace.OpenSolutionAsync(path, projectProgress, cancellationToken);
            progress?.Report($"Loaded solution with {solution.ProjectIds.Count} projects");
        }
        else if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report($"Loading project: {path}");
            var project = await workspace.OpenProjectAsync(path, projectProgress, cancellationToken);
            solution = project.Solution;
            progress?.Report($"Loaded project: {project.Name}");
        }
        else
        {
            throw new ArgumentException($"Unsupported file type: {path}. Expected .sln or .csproj");
        }

        return solution;
    }

    /// <summary>
    /// Filters out generated files that should be excluded from analysis
    /// </summary>
    public static bool ShouldAnalyzeDocument(Document document) =>
        FileFilter.ShouldAnalyze(document.FilePath);
}
