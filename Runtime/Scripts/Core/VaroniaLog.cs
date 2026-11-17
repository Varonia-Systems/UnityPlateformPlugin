using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Logger centralisé du package Varonia Back Office.
///
/// Les logs purement informatifs passent par <see cref="Log(object)"/> et ne sont émis
/// que lorsque <see cref="Verbose"/> est vrai — vrai par défaut en éditeur et en build de
/// développement, faux en build release. Cela évite le spam de la console et le coût
/// (allocation de strings, I/O) des logs en build casque de production.
///
/// Les avertissements et erreurs restent volontairement sur <c>UnityEngine.Debug.LogWarning</c>
/// / <c>LogError</c> : ils ne sont jamais filtrés.
/// </summary>
public static class VaroniaLog
{
    /// <summary>Active les logs informatifs. Modifiable au runtime si besoin.</summary>
    public static bool Verbose =
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        true;
#else
        false;
#endif

    public static void Log(object message)
    {
        if (Verbose) Debug.Log(message);
    }

    public static void Log(object message, Object context)
    {
        if (Verbose) Debug.Log(message, context);
    }
}
