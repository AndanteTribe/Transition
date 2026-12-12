using System.Runtime.CompilerServices;

#if UNITY_EDITOR
[assembly: InternalsVisibleTo("Transition.Editor")]
#endif

#if UNITY_INCLUDE_TESTS
[assembly: InternalsVisibleTo("Transition.Tests")]
#endif
