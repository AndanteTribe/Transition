#nullable enable

using System;
using System.IO;
using Unity.Loading;
using UnityEngine;

namespace Transition
{
    /// <summary>
    /// Registers the scene Content Directory before the Player loads its first scene.
    /// </summary>
    public static class ContentDirectorySceneRepositoryInitializer
    {
        /// <summary>
        /// The name of the scene Content Directory under StreamingAssets.
        /// </summary>
        public const string DirectoryName = "jp.andantetribe.transition.scenes";

#if !UNITY_EDITOR
        internal static ContentDirectoryHandle Handle { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
#if UNITY_WEBGL
            const string root = "/vfs_streamingassets";
#else
            var root = Application.streamingAssetsPath;
#endif
            var path = $"{root}/{DirectoryName}";
#if UNITY_ANDROID
            // StreamingAssets may be inside the APK, where Directory.Exists cannot see it.
            using var assets = UnityEngine.Android.AndroidApplication.currentContext.Call<AndroidJavaObject>("getAssets");
            if (assets.Call<string[]>("list", DirectoryName).Length == 0)
#else
            if (!Directory.Exists(path))
#endif
            {
                return;
            }

            Handle = ContentLoadManager.RegisterContentDirectory(path);
            if (!Handle.IsValid)
            {
                throw new InvalidOperationException($"Failed to register the scene repository content directory: {path}");
            }
        }
#endif
    }
}