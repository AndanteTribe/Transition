#nullable enable

using System;
using System.Collections.Generic;
using UnityEditor;

namespace Transition.Editor
{
    /// <summary>
    /// Validates Content Directory scene repositories.
    /// </summary>
    public static class ContentDirectorySceneRepositoryValidator
    {
        /// <summary>
        /// Returns warnings for invalid scene and popup registrations.
        /// </summary>
        /// <remarks>
        /// Returns a warning for each violation of the following rules:
        /// <list type="number">
        /// <item><description>Each entry must have a scene assigned.</description></item>
        /// <item><description>Each assigned GUID must resolve to an existing <see cref="SceneAsset"/>.</description></item>
        /// <item><description>A registered scene must not be enabled in the active Build Profile's Scene List.</description></item>
        /// <item><description>A scene may be shared across scene kinds but must appear only once within each kind.</description></item>
        /// <item><description>A scene must not be registered as both a regular scene and a popup.</description></item>
        /// <item><description>A scene must not be registered for more than one popup kind.</description></item>
        /// </list>
        /// </remarks>
        public static IReadOnlyList<string> Validate<TSceneKind, TPopupKind>(ContentDirectorySceneRepository<TSceneKind, TPopupKind> repository)
            where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
        {
            using var serialized = new SerializedObject(repository);
            return Validate(serialized);
        }

        internal static IReadOnlyList<string> Validate(SerializedObject repository) =>
            SceneRepositoryValidator.Validate(repository, static id => id.FindPropertyRelative("m_SceneGUID").guidValue);
    }
}