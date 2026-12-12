#if UNITY_EDITOR && ENABLE_ADDRESSABLE
#nullable enable

namespace Transition.Tests
{
    public sealed class AddressableRepository : AddressableSceneRepository<SceneKind, PopupKind> { }
}
#endif
