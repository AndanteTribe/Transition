#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Transition.Editor
{
    internal sealed class ContentDirectorySceneRepositoryBuildProcessor : BuildPlayerProcessor
    {
        private const string DirectoryName = ContentDirectorySceneRepositoryInitializer.DirectoryName;
        private const string WebManifest = "Library/PlayerDataCache/WebGLPreloadedStreamingAssets/" + DirectoryName + ".manifest";

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            if (File.Exists(WebManifest))
            {
                File.Delete(WebManifest);
            }
            var roots = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var guid in ContentDirectorySceneRepositoryInitializer.FindRepositoryGuids())
            {
                if (typeof(IContentDirectorySceneRepository).IsAssignableFrom(AssetDatabase.GetMainAssetTypeFromGUID(guid)))
                {
                    roots.Add(AssetDatabase.GUIDToAssetPath(guid));
                }
            }

            if (roots.Count == 0)
            {
                return;
            }

            var output = Path.GetFullPath(Path.Combine("Temp", DirectoryName));
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }

            var rootsByCompression = roots.GroupBy(static path =>
                AssetDatabase.LoadMainAssetAtPath(path) is IContentDirectorySceneRepository repository
                    ? repository.Compression
                    : throw new BuildFailedException($"Cannot load scene repository: {path}"));
            var index = 0;
            foreach (var group in rootsByCompression)
            {
                var name = (index++).ToString(CultureInfo.InvariantCulture);
                var report = BuildPipeline.BuildContentDirectory(new BuildContentDirectoryParameters
                {
                    name = $"{DirectoryName}.{name}",
                    outputPath = Path.Combine(output, name),
                    rootAssetPaths = group.ToArray(),
                    compression = group.Key,
                    extraScriptingDefines = context.BuildPlayerOptions.extraScriptingDefines,
                });
                if (report.summary.result != BuildResult.Succeeded)
                {
                    throw new BuildFailedException($"Scene repository content build ({name}) failed: {report.SummarizeErrors()}");
                }
                if (!BuildHistory.TryGetBuildReportDirectory(report.summary.buildSessionGuid, out var reportDirectory))
                {
                    throw new BuildFailedException($"Cannot locate the scene repository content build report ({name}).");
                }
                context.AddPreviousBuildReportDirectory(reportDirectory);
            }

            context.AddAdditionalPathToStreamingAssets(output, DirectoryName);
            if (context.BuildPlayerOptions.target == BuildTarget.WebGL)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(WebManifest)!);
                using var writer = File.CreateText(WebManifest);
                foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
                {
                    writer.WriteLine($"{DirectoryName}/{Path.GetRelativePath(output, file).Replace('\\', '/')}");
                }
            }
        }
    }
}