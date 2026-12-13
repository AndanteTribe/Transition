#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Transition.Editor
{
    /// <summary>
    /// Validates Addressables scene repositories.
    /// </summary>
    public static class AddressableSceneRepositoryValidator
    {
        /// <summary>
        /// Returns warnings for invalid scene and popup registrations.
        /// </summary>
        public static IReadOnlyList<string> Validate<TSceneKind, TPopupKind>(AddressableSceneRepository<TSceneKind, TPopupKind> repository)
            where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
        {
            using var serialized = new SerializedObject(repository);
            return Validate(serialized);
        }

        internal static IReadOnlyList<string> Validate(SerializedObject repository) =>
            SceneRepositoryValidator.Validate(repository, static reference =>
                reference.FindPropertyRelative("_scene").managedReferenceValue is AssetSceneReference scene &&
                GUID.TryParse(scene.AssetGUID, out var guid) ? guid : default);
    }
}
#endif