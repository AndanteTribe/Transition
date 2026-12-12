#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using UnityEngine.AddressableAssets;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Transition
{
    /// <summary>
    /// An Addressables reference that accepts only scene assets not enabled in the active Build Profile's Scene List.
    /// </summary>
    [Serializable]
    internal sealed class AssetSceneReference : AssetReference, IEquatable<AssetSceneReference>
    {
        public AssetSceneReference(string guid) : base(guid)
        {
        }

        public bool Equals(AssetSceneReference? other) =>
            other is not null && string.Equals(AssetGUID, other.AssetGUID, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is AssetSceneReference other && Equals(other);

        public override int GetHashCode() => AssetGUID?.GetHashCode() ?? 0;

#if UNITY_EDITOR
        public override bool ValidateAsset(UnityEngine.Object obj) =>
            obj is SceneAsset && ValidateAsset(AssetDatabase.GetAssetPath(obj));

        public override bool ValidateAsset(string path)
        {
            var guid = AssetDatabase.GUIDFromAssetPath(path);
            if (guid == default || AssetDatabase.GetMainAssetTypeFromGUID(guid) != typeof(SceneAsset))
            {
                return false;
            }

            foreach (var scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled && scene.guid == guid)
                {
                    return false;
                }
            }
            return true;
        }
#endif
    }
}

#endif