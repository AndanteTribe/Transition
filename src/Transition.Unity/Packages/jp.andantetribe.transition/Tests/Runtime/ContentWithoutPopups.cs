#if UNITY_EDITOR
#nullable enable

using UnityEngine;

namespace Transition.Tests
{
    public sealed class ContentWithoutPopups : ContentDirectorySceneRepository<SceneKind>
    {
        public bool UseLzma;
        public override BuildCompression Compression => UseLzma ? BuildCompression.LZMA : BuildCompression.Uncompressed;
    }
}
#endif