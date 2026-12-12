#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using UnityEngine;

namespace Transition
{
    [Serializable]
    internal sealed class SceneReference : IEquatable<SceneReference>
    {
        [SerializeReference]
        private AssetSceneReference? _scene;

        public bool IsAssigned => !string.IsNullOrEmpty(_scene?.AssetGUID);

        public AssetSceneReference? Scene
        {
            get => _scene;
            set => _scene = value;
        }

        private SceneReference()
        {
        }

        public bool Equals(SceneReference? other) => (_scene == null && other?._scene == null) || _scene?.Equals(other?._scene) == true;

        public override string ToString() => _scene?.ToString() ?? "";
    }
}

#endif