#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Transition.Editor
{
    [ExcludeFromCodeCoverage] // Unity registers these menus only in interactive Editor sessions.
    internal static partial class SceneRepositoryMenu
    {
        private delegate void AddMenuItem(string path, string shortcut, bool isChecked, int priority, Action execute, Func<bool>? validate);

        [OnCodeInitializing]
        private static void Initialize()
        {
            if (!Application.isBatchMode)
            {
                EditorApplication.delayCall += Register;
            }
        }

        private static void Register()
        {
            IEnumerable<Type> types = TypeCache.GetTypesDerivedFrom(typeof(ContentDirectorySceneRepository<,>));
#if ENABLE_ADDRESSABLE
            types = types.Concat(TypeCache.GetTypesDerivedFrom(typeof(AddressableSceneRepository<,>)));
#endif
            // Unity exposes dynamic menu registration only through its internal Menu.AddMenuItem.
            if (Delegate.CreateDelegate(typeof(AddMenuItem), typeof(Menu), "AddMenuItem", false, false) is not AddMenuItem addMenuItem)
            {
                Debug.LogWarning("Transition could not register scene repository menus. Use [CreateAssetMenu] on your repository instead.");
                return;
            }

            var assemblies = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies)
                .Select(static assembly => assembly.name)
                .ToHashSet(StringComparer.Ordinal);
            var repositories = types
                .Where(type => type is { IsAbstract: false, ContainsGenericParameters: false, IsNested: false }
                               && !type.IsDefined(typeof(CreateAssetMenuAttribute), false)
                               && assemblies.Contains(type.Assembly.GetName().Name))
                .GroupBy(static type => ObjectNames.NicifyVariableName(type.Name))
                .OrderBy(static group => group.Key, StringComparer.Ordinal);
            foreach (var group in repositories)
            {
                var name = group.Key;
                foreach (var type in group)
                {
                    var label = group.Count() == 1 ? name : $"{name} ({type.FullName})";
                    addMenuItem(
                        $"Assets/Create/Transition/{label}",
                        string.Empty,
                        false,
                        0,
                        () => ProjectWindowUtil.CreateAsset(ScriptableObject.CreateInstance(type), $"New {name}.asset"),
                        null);
                }
            }
        }
    }
}