using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VaroniaBackOffice
{
    /// <summary>
    /// Builds each DLC alone, with its own catalog, by running a normal Addressables build where its group is the only one included.
    /// The settings are changed in memory for that time only, and the game's own Addressables content is set aside then put back.
    /// </summary>
    sealed class VaroniaDlcBuilder : IVaroniaDlcProvider
    {
        static readonly VaroniaDlcBuilder instance = new VaroniaDlcBuilder();

        List<VaroniaDlcState> states = new List<VaroniaDlcState>();
        IEnumerator<bool> check;
        (uint, uint) checkedAt; // state of the project's assets at the last complete check

        [InitializeOnLoadMethod]
        static void Register()
        {
            VaroniaDlcGameContent.Recover();
            VaroniaDlcRegistry.Provider = instance;
            VaroniaDlc.EditorFolder = () =>
            {
                var settings = AddressableAssetSettingsDefaultObject.Settings;
                return settings != null && settings.ActivePlayModeDataBuilder is BuildScriptPackedPlayMode ? VaroniaDlcStore.Root + "/" + VaroniaDlcFormat.Folder : null;
            };
            AddressableAssetSettings.OnModificationGlobal += (_, change, _) =>
            {
                instance.checkedAt = default;
                if (change is AddressableAssetSettings.ModificationEvent.GroupAdded or AddressableAssetSettings.ModificationEvent.GroupRemoved
                    or AddressableAssetSettings.ModificationEvent.GroupRenamed) instance.ListGroups();
            };
            EditorApplication.delayCall += instance.ListGroups;
        }

        // ─── State ───────────────────────────────────────────────────────────────

        public IReadOnlyList<VaroniaDlcState> Dlcs => states;

        void ListGroups()
        {
            if (!VaroniaDlcGroup.PlatformSupported) { states = new List<VaroniaDlcState>(); return; }
            // A DLC already checked keeps its state while it is checked again
            states = VaroniaDlcGroup.FindAll().Select(g =>
            {
                var known = states.Find(s => s.Id == g.Id && s.Name == g.Name && s.Problem == null && g.Problem == null);
                return known ?? new VaroniaDlcState { Id = g.Id, Name = g.Name, Problem = g.Problem, Checked = g.Problem != null };
            }).ToList();
        }

        public void RequestCheck()
        {
            if (check != null || checkedAt == AssetsNow) return;
            check = Check().GetEnumerator();
            EditorApplication.update += CheckALittle;
        }

        public void CheckNow()
        {
            StopCheck();
            foreach (var _ in Check()) { }
        }

        static (uint, uint) AssetsNow => (AssetDatabase.GlobalArtifactDependencyVersion, AssetDatabase.GlobalArtifactProcessedVersion);

        void CheckALittle()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isUpdating || EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer) return;
            var clock = Stopwatch.StartNew();
            try
            {
                while (clock.ElapsedMilliseconds < 12)
                    if (!check.MoveNext()) { StopCheck(); return; }
            }
            catch (Exception e)
            {
                StopCheck();
                Debug.LogWarning("[DLC] Check stopped: " + e.Message);
            }
        }

        void StopCheck()
        {
            EditorApplication.update -= CheckALittle;
            check = null;
        }

        IEnumerable<bool> Check()
        {
            ListGroups();
            if (!VaroniaDlcGroup.PlatformSupported) yield break;
            foreach (var dlc in VaroniaDlcGroup.FindAll().Where(d => d.Problem == null))
            {
                var inputs = new VaroniaDlcInputs();
                foreach (bool step in inputs.Read(dlc)) yield return step;
                Store(Describe(dlc, inputs));
            }
            checkedAt = AssetsNow;
        }

        void Store(VaroniaDlcState state)
        {
            int index = states.FindIndex(s => s.Id == state.Id);
            if (index >= 0) states[index] = state;
        }

        static VaroniaDlcState Describe(VaroniaDlcGroup dlc, VaroniaDlcInputs inputs)
        {
            var state = new VaroniaDlcState { Id = dlc.Id, Name = dlc.Name, Checked = true, Root = Path.GetFullPath(VaroniaDlcStore.Root), Compatibility = inputs.Compatibility };
            if (!VaroniaDlcStore.TryRead(dlc.Id, out var manifest, out var record)) return state;
            state.Built = true;
            state.Changes = inputs.ChangesSince(record);
            state.UpToDate = state.Changes == null;
            if (state.UpToDate) state.Compatibility = manifest.Compatibility;
            state.BuildId = manifest.BuildId;
            state.BuiltAt = VaroniaDlcStore.BuiltAt(manifest.BuildId);
            state.Duration = TimeSpan.FromSeconds(record.Seconds);
            state.Size = manifest.Files.Sum(f => f.Size);
            return state;
        }

        // ─── Construction ────────────────────────────────────────────────────────

        public void Build(string id)
        {
            try { BuildNow(id); }
            finally { VaroniaDlcRegistry.RaiseAfterBuild(id); }
        }

        void BuildNow(string id)
        {
            var dlc = VaroniaDlcGroup.FindAll().Find(d => d.Id == id) ?? throw new InvalidOperationException($"No Addressables group for the DLC \"{id}\".");
            if (dlc.Problem != null) throw new InvalidOperationException($"DLC {dlc.Name}: {dlc.Problem}");
            if (!VaroniaDlcGroup.PlatformSupported) throw new InvalidOperationException("Switch the project to Windows 64-bit to build a DLC.");
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer) throw new InvalidOperationException("Unity is busy.");
            if (EditorUtility.scriptCompilationFailed) throw new InvalidOperationException("Fix the script errors before building a DLC.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException($"Save the scene {SceneManager.GetSceneAt(i).name} before building a DLC.");

            StopCheck();
            dlc.KeepOutOfGame();
            VaroniaDlcRegistry.RaiseBeforeBuild(dlc.Id);
            // Unity saves everything when it builds bundles. Doing it first leaves nothing to save while the settings are changed.
            AssetDatabase.SaveAssets();

            var clock = Stopwatch.StartNew();
            var inputs = VaroniaDlcInputs.Collect(dlc);
            string work = VaroniaDlcStore.Root + "/work", files = work + "/files", link = work + "/link.xml";
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(files);

            string catalog;
            using (new VaroniaDlcGameContent.SetAside())
            using (new VaroniaDlcOnlySettings(dlc, files, work))
            {
                AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
                if (!string.IsNullOrEmpty(result.Error))
                {
                    if (result.Error.Contains("Cancel")) throw new OperationCanceledException();
                    throw new InvalidOperationException($"DLC {dlc.Name}: {result.Error}");
                }

                string output = Addressables.BuildPath;
                if (Directory.EnumerateFiles(output, "*.bundle", SearchOption.AllDirectories).Any())
                    throw new InvalidOperationException($"DLC {dlc.Name}: some bundles were written outside the DLC.");
                catalog = Directory.EnumerateFiles(output, "catalog.*").Select(Path.GetFileName).Single(n => n == "catalog.bin" || n == "catalog.json");
                File.Move(output + "/" + catalog, files + "/" + catalog);
                File.Move(output + "/AddressablesLink/link.xml", link);
            }

            if (!Mentions(files + "/" + catalog, VaroniaDlcFormat.PathVariable(dlc.Id)))
                throw new InvalidOperationException($"DLC {dlc.Name}: its catalog does not point to its folder.");

            string buildId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var manifest = new VaroniaDlcManifest
            {
                Id = dlc.Id, Name = dlc.Name, BuildId = buildId, Compatibility = inputs.Compatibility, Catalog = catalog,
                Files = new DirectoryInfo(files).GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => new VaroniaDlcFile { Name = f.Name, Size = f.Length }).ToList()
            };
            File.WriteAllText(files + "/" + VaroniaDlcFormat.ManifestFile, JsonUtility.ToJson(manifest, true));
            var record = new VaroniaDlcRecord
            {
                BuildId = buildId, Unity = Application.unityVersion, Seconds = clock.Elapsed.TotalSeconds, Tags = inputs.Tags, Layers = inputs.Layers,
                Content = VaroniaDlcRecord.Lines(inputs.Content), Scripts = VaroniaDlcRecord.Lines(inputs.Scripts)
            };

            // The previous construction stays until this one is complete. Stopped in between, the build IDs differ and the DLC counts as never built.
            string delivered = VaroniaDlcStore.Delivered(dlc.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(delivered));
            if (Directory.Exists(delivered)) Directory.Delete(delivered, true);
            Directory.Move(files, delivered);
            File.Copy(link, VaroniaDlcStore.LinkXml(dlc.Id), true);
            File.WriteAllText(VaroniaDlcStore.Record(dlc.Id), JsonUtility.ToJson(record));
            Directory.Delete(work, true);

            ListGroups();
            Store(Describe(dlc, inputs));
            Debug.Log($"[DLC] {dlc.Name} built in {clock.Elapsed:h\\:mm\\:ss}: {Path.GetFullPath(delivered)}");
        }

        static bool Mentions(string catalog, string text)
        {
            ReadOnlySpan<byte> bytes = File.ReadAllBytes(catalog);
            return bytes.IndexOf(new ReadOnlySpan<byte>(Encoding.UTF8.GetBytes(text))) >= 0 || bytes.IndexOf(new ReadOnlySpan<byte>(Encoding.Unicode.GetBytes(text))) >= 0;
        }
    }

    /// <summary>While it lives, an Addressables build makes this DLC and nothing else. In memory only: nothing is marked as modified.</summary>
    sealed class VaroniaDlcOnlySettings : IDisposable
    {
        readonly List<(object owner, FieldInfo field, object value)> changed = new List<(object, FieldInfo, object)>();
        readonly Dictionary<Object, byte[]> onDisk = new Dictionary<Object, byte[]>();

        public VaroniaDlcOnlySettings(VaroniaDlcGroup dlc, string files, string work)
        {
            var settings = dlc.Group.Settings;
            var schemas = settings.groups.Where(g => g != null).Select(g => g.GetSchema<BundledAssetGroupSchema>()).Where(s => s != null).ToList();
            foreach (Object asset in schemas.Cast<Object>().Append(settings)) onDisk[asset] = File.ReadAllBytes(AssetDatabase.GetAssetPath(asset));
            try
            {
                var schema = dlc.Schema;
                if (schema.UseDefaultSchemaSettings)
                {
                    // Keep the values in force, then change some of them
                    foreach (var field in typeof(BundledAssetGroupSchema).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(f => f.Name.StartsWith("m_")))
                        if (typeof(BundledAssetGroupSchema).GetProperty(field.Name.Substring(2)) is PropertyInfo value && value.PropertyType == field.FieldType)
                            Set(schema, field.Name, value.GetValue(schema));
                    Set(schema, "m_UseDefaultSchemaSettings", false);
                }

                foreach (var other in schemas) Set(other, "m_IncludeInBuild", other == schema);
                Set(schema, "m_UseCustomPaths", true); // the paths below are values, not profile variables
                Set(schema.BuildPath, "m_Id", files);
                Set(schema.LoadPath, "m_Id", "{" + VaroniaDlcFormat.PathVariable(dlc.Id) + "}");
                // Same names at each construction: installing a new version over the old one replaces its files
                Set(schema, "m_BundleNaming", BundledAssetGroupSchema.BundleNamingStyle.NoHash);

                // Bundles shared by all the groups: in the DLC, with a name of its own, or two DLCs could not be loaded together
                Set(settings, "m_SharedBundleSettings", SharedBundleSettings.CustomGroup);
                Set(settings, "m_SharedBundleSettingsCustomGroupIndex", settings.groups.IndexOf(dlc.Group));
                Set(settings, "m_BuiltInBundleNaming", BuiltInBundleNaming.Custom);
                Set(settings, "mBuiltInBundleCustomNaming", "dlc_" + dlc.Id.ToLowerInvariant());
                Set(settings, "m_MonoScriptBundleNaming", MonoScriptBundleNaming.Custom);
                Set(settings, "m_MonoScriptBundleCustomNaming", "dlc_" + dlc.Id.ToLowerInvariant());

                Set(settings, "m_BuildRemoteCatalog", false);
                Set(settings, "m_ExtractTypeTreeData", false);
                Set(settings, "m_ContentStateBuildPath", work); // the game's own state file is not touched
                // Its question about build reports would wait for a click in the middle of the build
                typeof(ProjectConfigData).GetProperty("UserHasBeenInformedAboutBuildReportSettingPreBuild", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.SetValue(null, true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void Set(object owner, string name, object value)
        {
            var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingFieldException($"This version of Addressables is not supported: {owner.GetType().Name}.{name} is missing.");
            changed.Add((owner, field, field.GetValue(owner)));
            field.SetValue(owner, value);
        }

        public void Dispose()
        {
            for (int i = changed.Count - 1; i >= 0; i--) changed[i].field.SetValue(changed[i].owner, changed[i].value);
            changed.Clear();
            // If something had them saved in the meantime, save them again with their own values
            foreach (var asset in onDisk)
            {
                if (File.ReadAllBytes(AssetDatabase.GetAssetPath(asset.Key)).SequenceEqual(asset.Value)) continue;
                EditorUtility.SetDirty(asset.Key);
                AssetDatabase.SaveAssetIfDirty(asset.Key);
            }
        }
    }

    /// <summary>The Addressables content that goes inside the game (Library/com.unity.addressables/aa/Windows).</summary>
    static class VaroniaDlcGameContent
    {
        static string Folder => Addressables.BuildPath;
        static string Aside => VaroniaDlcStore.Root + "/game-content";

        /// <summary>Addressables always writes its catalog in the same place: the game's content waits next door.</summary>
        public sealed class SetAside : IDisposable
        {
            public SetAside()
            {
                Recover();
                Directory.CreateDirectory(Aside);
                if (Directory.Exists(Folder)) Directory.Move(Folder, Aside + "/content");
            }

            public void Dispose() => Recover();
        }

        /// <summary>Puts the game's content back. Also runs when the Editor starts, in case it was stopped during a DLC build.</summary>
        public static void Recover()
        {
            if (!Directory.Exists(Aside)) return;
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            if (Directory.Exists(Aside + "/content")) Directory.Move(Aside + "/content", Folder);
            Directory.Delete(Aside, true);
        }

        /// <summary>Before a game build: its content must exist, even empty, for a DLC to load, and must not contain one.</summary>
        public static void Prepare(AddressableAssetSettings settings, List<VaroniaDlcGroup> dlcs)
        {
            if (BuiltWithGame(settings) || IsClean(dlcs)) return;
            Debug.Log("[DLC] Building the game's own Addressables content, without the DLCs…");
            AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
            if (!string.IsNullOrEmpty(result.Error)) throw new UnityEditor.Build.BuildFailedException("Addressables content of the game: " + result.Error);
        }

        static bool BuiltWithGame(AddressableAssetSettings settings) =>
            settings.BuildAddressablesWithPlayerBuild == AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer ||
            settings.BuildAddressablesWithPlayerBuild == AddressableAssetSettings.PlayerBuildOption.PreferencesValue &&
            EditorPrefs.GetBool("Addressables.BuildAddressablesWithPlayerBuild", true);

        static bool IsClean(List<VaroniaDlcGroup> dlcs)
        {
            if (!File.Exists(Folder + "/settings.json")) return false;
            var names = dlcs.Select(d => d.Group.Name.Replace(" ", "").ToLowerInvariant() + "_").ToList(); // how Addressables names a group's bundles
            return !Directory.EnumerateFiles(Folder, "*.bundle", SearchOption.AllDirectories).Any(b => names.Any(n => Path.GetFileName(b).StartsWith(n, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
