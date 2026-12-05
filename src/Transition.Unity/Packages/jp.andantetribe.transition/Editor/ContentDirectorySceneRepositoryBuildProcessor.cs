#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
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
            foreach (var type in TypeCache.GetTypesDerivedFrom(typeof(ContentDirectorySceneRepository<,>)))
            {
                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                foreach (var guid in AssetDatabase.FindAssets($"t:{type.Name}"))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (AssetDatabase.GetMainAssetTypeAtPath(path) == type)
                    {
                        roots.Add(path);
                    }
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
            Directory.CreateDirectory(output);
            var paths = new string[roots.Count];
            roots.CopyTo(paths);
            var report = BuildPipeline.BuildContentDirectory(new BuildContentDirectoryParameters
            {
                outputPath = output,
                rootAssetPaths = paths,
                extraScriptingDefines = context.BuildPlayerOptions.extraScriptingDefines,
            });
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new BuildFailedException($"Scene repository content build failed: {report.SummarizeErrors()}");
            }
            if (!BuildHistory.TryGetBuildReportDirectory(report.summary.buildSessionGuid, out var reportDirectory))
            {
                throw new BuildFailedException("Cannot locate the scene repository content build report.");
            }

            context.AddPreviousBuildReportDirectory(reportDirectory);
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
