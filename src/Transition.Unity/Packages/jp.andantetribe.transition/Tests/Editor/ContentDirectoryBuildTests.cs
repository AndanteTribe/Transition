#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Transition.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Transition.Tests
{
    public sealed class ContentDirectoryBuildTests
    {
        private const string DirectoryName = ContentDirectorySceneRepositoryInitializer.DirectoryName;
        private const string Output = "Temp/" + DirectoryName;
        private const string Manifest = "Library/PlayerDataCache/WebGLPreloadedStreamingAssets/" + DirectoryName + ".manifest";

        [Test]
        public void LoadReturnsFirstRepositoryOrFiltersByAssetName()
        {
            var folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", $"TransitionTests_{Guid.NewGuid():N}"));
            try
            {
                Assert.That(ContentRepository.Load(), Is.Null);
                var first = ScriptableObject.CreateInstance<ContentRepository>();
                var second = ScriptableObject.CreateInstance<ContentRepository>();
                AssetDatabase.CreateAsset(first, $"{folder}/First.asset");
                AssetDatabase.CreateAsset(second, $"{folder}/Second.asset");

                var loaded = ContentRepository.Load();
                Assert.That(loaded, Is.SameAs(first).Or.SameAs(second));
                Assert.That(ContentRepository.Load(""), Is.SameAs(loaded));
                Assert.That(ContentRepository.Load("First"), Is.SameAs(first));
                Assert.That(ContentRepository.Load("Second"), Is.SameAs(second));
                Assert.That(ContentRepository.Load("second"), Is.Null);
                Assert.That(ContentRepository.Load("Missing"), Is.Null);

                Assert.That(AssetDatabase.MoveAsset($"{folder}/First.asset", $"{folder}/Renamed.asset"), Is.Empty);
                Assert.That(ContentRepository.Load("First"), Is.Null);
                Assert.That(ContentRepository.Load("Renamed"), Is.SameAs(first));
                Assert.That(AssetDatabase.DeleteAsset($"{folder}/Second.asset"), Is.True);
                var replacement = ScriptableObject.CreateInstance<ContentWithoutPopups>();
                AssetDatabase.CreateAsset(replacement, $"{folder}/Second.asset");
                Assert.That(ContentRepository.Load("Second"), Is.Null);
                Assert.That(ContentWithoutPopups.Load("Second"), Is.SameAs(replacement));
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void BuildsOneDirectoryPerCompressionAndIncludesAllFilesInTheWebManifest()
        {
            // PrepareForBuild discovers all repository assets in the project and clears the last build.
            if (AssetDatabase.FindAssetGUIDs($"t:{typeof(ContentDirectorySceneRepository<,>).Name}").Length != 0)
            {
                Assert.Ignore("Requires a project without existing Content Directory repositories.");
            }

            Assert.That(TypeCache.GetTypesDerivedFrom<BuildPlayerProcessor>(), Does.Contain(typeof(ContentDirectorySceneRepositoryBuildProcessor)));
            var processor = new ContentDirectorySceneRepositoryBuildProcessor();
            var suffix = "." + Guid.NewGuid().ToString("N");
            SceneTestAssets.Setup();
            try
            {
                if (Directory.Exists(Output))
                {
                    Directory.Move(Output, Output + suffix);
                }
                if (File.Exists(Manifest))
                {
                    File.Move(Manifest, Manifest + suffix);
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Manifest)!);
                    File.WriteAllText(Manifest, "obsolete");
                    processor.PrepareForBuild(CreateContext());
                    Assert.That(File.Exists(Manifest), Is.False);
                    Assert.That(Directory.Exists(Output), Is.False);

                    var repository = ScriptableObject.CreateInstance<ContentRepository>();
                    using (var serialized = new SerializedObject(repository))
                    {
                        SceneTestAssets.Add(serialized, SceneKind.Title, SceneTestAssets.Guid("Title"));
                        SceneTestAssets.Add(serialized, PopupKind.Menu, SceneTestAssets.Guid("Popup"));
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                    AssetDatabase.CreateAsset(repository, $"{SceneTestAssets.Folder}/Repository.asset");
                    AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<ContentRepository>(), $"{SceneTestAssets.Folder}/Second.asset");
                    var uncompressed = ScriptableObject.CreateInstance<ContentWithoutPopups>();
                    var lzma = ScriptableObject.CreateInstance<ContentWithoutPopups>();
                    lzma.UseLzma = true;
                    AssetDatabase.CreateAsset(uncompressed, $"{SceneTestAssets.Folder}/Uncompressed.asset");
                    AssetDatabase.CreateAsset(lzma, $"{SceneTestAssets.Folder}/LZMA.asset");

                    Directory.CreateDirectory(Output);
                    File.WriteAllText(Output + "/obsolete", "");
                    processor.PrepareForBuild(CreateContext());
                    Assert.That(File.Exists(Output + "/obsolete"), Is.False);
                    var directories = Directory.GetDirectories(Output);
                    CollectionAssert.AreEquivalent(new[] { "0", "1", "2" }, directories.Select(Path.GetFileName));
                    Assert.That(directories.All(path => Directory.EnumerateFiles(path).Any()), Is.True);
                    Assert.That(directories.Count(path => Directory.EnumerateFiles(path, "*.archive").Any()), Is.EqualTo(2));
                    var files = Directory.GetFiles(Output, "*", SearchOption.AllDirectories);
                    CollectionAssert.AreEquivalent(files.Select(file => Path.GetRelativePath("Temp", file).Replace('\\', '/')),
                        File.ReadAllLines(Manifest));
                }
                finally
                {
                    File.Delete(Manifest);
                    if (Directory.Exists(Output))
                    {
                        Directory.Delete(Output, true);
                    }
                }
            }
            finally
            {
                if (Directory.Exists(Output + suffix))
                {
                    Directory.Move(Output + suffix, Output);
                }
                if (File.Exists(Manifest + suffix))
                {
                    File.Move(Manifest + suffix, Manifest);
                }
                SceneTestAssets.Cleanup();
            }
        }

        // Unity exposes the processor callback publicly but constructs its argument internally.
        private static BuildPlayerContext CreateContext() => (BuildPlayerContext)Activator.CreateInstance(
            typeof(BuildPlayerContext), BindingFlags.NonPublic | BindingFlags.Instance, null,
            new object[] { new BuildPlayerOptions { target = BuildTarget.WebGL } }, null);
    }
}