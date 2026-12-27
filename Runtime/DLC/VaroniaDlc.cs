using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace VaroniaBackOffice
{
    /// <summary>What happened to an installed DLC when the game started.</summary>
    readonly struct VaroniaDlcResult
    {
        public readonly string Name;

        /// <summary>Why it was ignored, or null if it is loaded.</summary>
        public readonly string Refusal;

        public VaroniaDlcResult(string name, string refusal) { Name = name; Refusal = refusal; }
    }

    /// <summary>
    /// The DLCs installed with the game, in the DLC folder beside the executable (see <see cref="VaroniaDlcFormat"/>).
    /// When the game starts, those made for this version of the game join Addressables: their addresses then load like any other.
    /// The others are ignored, with the reason on screen (<see cref="VaroniaDlcToast"/>) and in the log, and the game runs as if they were not there.
    /// This assembly only exists in projects that have the Addressables package.
    /// </summary>
    public static class VaroniaDlc
    {
        static readonly Dictionary<string, bool> tried = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly List<VaroniaDlcManifest> loaded = new List<VaroniaDlcManifest>();

        internal static readonly List<VaroniaDlcResult> Results = new List<VaroniaDlcResult>();

        /// <summary>The DLCs this game loaded.</summary>
        public static IReadOnlyList<VaroniaDlcManifest> Loaded => loaded;

        public static bool IsLoaded(string id) => tried.TryGetValue(id, out bool ok) && ok;

#if UNITY_EDITOR
        /// <summary>
        /// Folder of the DLCs built on this PC when Play Mode uses the existing Addressables build, otherwise null:
        /// "Use Asset Database" finds the files of a DLC in the project, there is nothing to load.
        /// </summary>
        public static Func<string> EditorFolder;
#endif

        static string InstallFolder
        {
            get
            {
#if UNITY_EDITOR
                return EditorFolder?.Invoke();
#elif UNITY_STANDALONE_WIN
                return Path.Combine(Path.GetDirectoryName(Application.dataPath), VaroniaDlcFormat.Folder);
#else
                return null;
#endif
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Forget()
        {
            tried.Clear();
            loaded.Clear();
            Results.Clear();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void LoadInstalled()
        {
            string folder = InstallFolder;
            if (folder == null || !Directory.Exists(folder)) return;
            foreach (string dlc in Directory.GetDirectories(folder)) Load(Path.GetFileName(dlc));
        }

        /// <summary>
        /// Loads an installed DLC if it is not loaded yet. The game does it for all of them before its first scene:
        /// call this only to be sure of one of them earlier. False if it is not installed or not for this game.
        /// </summary>
        public static bool Load(string id)
        {
            if (tried.TryGetValue(id, out bool done)) return done;
            tried[id] = false;
            try
            {
                string root = InstallFolder;
                string folder = root == null ? null : Path.Combine(root, id);
                if (folder == null || !File.Exists(Path.Combine(folder, VaroniaDlcFormat.ManifestFile))) return false;

                var manifest = JsonUtility.FromJson<VaroniaDlcManifest>(File.ReadAllText(Path.Combine(folder, VaroniaDlcFormat.ManifestFile)));
                string refusal = Refusal(manifest, id, folder) ?? AddToAddressables(manifest, folder);
                if (refusal != null)
                {
                    Results.Add(new VaroniaDlcResult(manifest?.Name ?? id, refusal));
                    Debug.LogWarning($"[DLC] {id} ignored: {refusal}");
                    return false;
                }

                loaded.Add(manifest);
                Results.Add(new VaroniaDlcResult(manifest.Name, null));
                Debug.Log($"[DLC] {manifest.Name} loaded ({manifest.BuildId})");
                return tried[id] = true;
            }
            catch (Exception e)
            {
                Results.Add(new VaroniaDlcResult(id, Damaged));
                Debug.LogError($"[DLC] {id} ignored: {e}");
                return false;
            }
        }

        internal static string Text(string french, string english) => Application.systemLanguage == SystemLanguage.French ? french : english;

        static string Damaged => Text("Ses fichiers sont abîmés. Il faut le réinstaller.", "Its files are damaged. Install it again.");

        static string Refusal(VaroniaDlcManifest manifest, string id, string folder)
        {
            if (manifest == null || !string.Equals(manifest.Id, id, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(manifest.Catalog))
                return Damaged;
#if !UNITY_EDITOR
            string expected = Expected(manifest.Id);
            if (expected == null) return Text("Cette version du jeu a été construite sans lui.", "This version of the game was built without it.");
            if (expected != manifest.Compatibility) return Text("Il est fait pour une autre version du jeu. Installe le jeu et le DLC de la même version.",
                "It was made for another version of the game. Install the game and the DLC of the same version.");
#endif
            foreach (var file in manifest.Files)
            {
                var info = new FileInfo(Path.Combine(folder, file.Name));
                if (!info.Exists) return Text($"Il est incomplet : {file.Name} manque. Il faut le réinstaller.", $"It is incomplete: {file.Name} is missing. Install it again.");
                if (info.Length != file.Size) return Text($"Il est incomplet : {file.Name} est coupé. Il faut le réinstaller.", $"It is incomplete: {file.Name} is cut short. Install it again.");
            }

            return null;
        }

#if !UNITY_EDITOR
        static string Expected(string id)
        {
            string path = Path.Combine(Application.streamingAssetsPath, VaroniaDlcFormat.AcceptedFile);
            if (!File.Exists(path)) return null;
            var accepted = JsonUtility.FromJson<VaroniaAcceptedDlcs>(File.ReadAllText(path));
            return accepted?.DLC.Find(dlc => string.Equals(dlc.Id, id, StringComparison.OrdinalIgnoreCase))?.Compatibility;
        }
#endif

        static string AddToAddressables(VaroniaDlcManifest manifest, string folder)
        {
            // Without its own content, starting Addressables only writes errors
            if (!File.Exists(Path.Combine(Addressables.RuntimePath, "settings.json"))) return Text("Le jeu n'a pas de contenu Addressables.", "The game has no Addressables content.");

            AddressablesRuntimeProperties.SetPropertyValue(VaroniaDlcFormat.PathVariable(manifest.Id), folder.Replace('\\', '/'));
            var start = Addressables.InitializeAsync(false);
            start.WaitForCompletion();
            bool ready = start.Status == AsyncOperationStatus.Succeeded;
            Addressables.Release(start);
            if (!ready) return Text("Addressables n'a pas démarré.", "Addressables did not start.");

            var catalog = Addressables.LoadContentCatalogAsync(Path.Combine(folder, manifest.Catalog).Replace('\\', '/'), false);
            catalog.WaitForCompletion();
            string error = catalog.Status == AsyncOperationStatus.Succeeded ? null : Damaged; // Addressables has logged the details
            Addressables.Release(catalog);
            return error;
        }
    }
}
