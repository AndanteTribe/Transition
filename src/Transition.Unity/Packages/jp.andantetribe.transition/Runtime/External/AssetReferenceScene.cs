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
    /// An Addressables reference that accepts only scene assets.
    /// </summary>
    [Serializable]
    public sealed class AssetReferenceScene : AssetReference
    {
        public AssetReferenceScene(string guid) : base(guid)
        {
        }

#if UNITY_EDITOR
        public override bool ValidateAsset(UnityEngine.Object obj) => obj is SceneAsset;

        public override bool ValidateAsset(string path) => AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(SceneAsset);
#endif
    }
}

#endif