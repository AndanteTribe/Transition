#nullable enable

using System;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#else
using System.IO;
using Unity.Loading;
using Object = UnityEngine.Object;
#endif

namespace Transition
{
    /// <summary>
    /// Registers the scene Content Directories before the Player loads its first scene.
    /// </summary>
    public static class ContentDirectorySceneRepositoryInitializer
    {
        /// <summary>
        /// The parent folder of the scene Content Directories under StreamingAssets.
        /// </summary>
        public const string DirectoryName = "jp.andantetribe.transition.scenes";

#if UNITY_EDITOR
        private static GUID[]? s_repositoryGuids;
        private static (uint Dependencies, uint Processed) s_assetVersion;

        internal static ReadOnlySpan<GUID> FindRepositoryGuids()
        {
            var version = (AssetDatabase.GlobalArtifactDependencyVersion, AssetDatabase.GlobalArtifactProcessedVersion);
            if (s_repositoryGuids == null || s_assetVersion != version)
            {
                // Type.Name includes the generic arity Unity needs to match derived repositories.
                s_repositoryGuids = AssetDatabase.FindAssetGUIDs($"t:{typeof(ContentDirectorySceneRepository<,>).Name}");
                s_assetVersion = version;
            }
            return s_repositoryGuids;
        }
#else
        private static (ContentDirectoryHandle Handle, Object[]? Roots)[]? s_directories;

        internal static T? FindRootAsset<T>(string name) where T : ScriptableObject
        {
            foreach (ref var directory in s_directories.AsSpan())
            {
                // Directories stay registered for the lifetime of the Player.
                var roots = directory.Roots ??= ContentLoadManager.GetRootAssets(directory.Handle);
                foreach (var root in roots)
                {
                    if (root is T repository && repository != null && (name == "" || repository.name == name))
                    {
                        return repository;
                    }
                }
            }
            return null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
#if UNITY_WEBGL
            const string root = "/vfs_streamingassets/" + DirectoryName;
#else
            var root = $"{Application.streamingAssetsPath}/{DirectoryName}";
#endif
#if UNITY_ANDROID
            // StreamingAssets may be inside the APK, where System.IO cannot enumerate them.
            using var assets = UnityEngine.Android.AndroidApplication.currentContext.Call<AndroidJavaObject>("getAssets");
            var directories = assets.Call<string[]>("list", DirectoryName);
#else
            if (!Directory.Exists(root))
            {
                return;
            }
            var directories = Directory.GetDirectories(root);
#endif
            // Keep the first match returned by Load() independent of filesystem enumeration order.
            Array.Sort(directories, StringComparer.Ordinal);
            var entries = new (ContentDirectoryHandle, Object[]?)[directories.Length];
            for (var i = 0; i < directories.Length; i++)
            {
#if UNITY_ANDROID
                var path = $"{root}/{directories[i]}";
#else
                var path = directories[i];
#endif
                var handle = ContentLoadManager.RegisterContentDirectory(path);
                if (!handle.IsValid)
                {
                    throw new InvalidOperationException($"Failed to register the scene repository content directory: {path}");
                }
                entries[i] = (handle, null);
            }
            s_directories = entries;
        }
#endif
    }
}