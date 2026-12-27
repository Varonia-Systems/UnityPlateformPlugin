using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Build.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace VaroniaBackOffice
{
    /// <summary>An Addressables group whose name starts with "DLC" ("DLC Zombies") is a DLC.</summary>
    sealed class VaroniaDlcGroup
    {
        public string Id, Name, Problem;
        public AddressableAssetGroup Group;
        public BundledAssetGroupSchema Schema;

        /// <summary>DLCs are for the Windows game, the only one installed from archives.</summary>
        public static bool PlatformSupported => EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64;

        public static List<VaroniaDlcGroup> FindAll()
        {
            var found = new List<VaroniaDlcGroup>();
            var settings = AddressableAssetSettingsDefaultObject.SettingsExists ? AddressableAssetSettingsDefaultObject.Settings : null;
            if (settings == null) return found;

            foreach (var group in settings.groups)
            {
                if (group == null || !group.Name.StartsWith("DLC", StringComparison.OrdinalIgnoreCase)) continue;
                string name = group.Name.Substring(3).Trim(' ', '-', '_', ':', '.');
                var dlc = new VaroniaDlcGroup { Name = name, Id = MakeId(name), Group = group, Schema = group.GetSchema<BundledAssetGroupSchema>() };
                if (dlc.Id.Length == 0) { dlc.Name = group.Name; dlc.Problem = "Name the group \"DLC <name>\"."; }
                else if (dlc.Schema == null) dlc.Problem = "The group has no \"Content Packing & Loading\" schema.";
                else if (group.entries.Count == 0) dlc.Problem = "The group is empty.";
                found.Add(dlc);
            }

            foreach (var twins in found.Where(d => d.Id.Length > 0).GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                foreach (var dlc in twins) dlc.Problem = "Several groups have this name.";
            return found;
        }

        static string MakeId(string name)
        {
            var id = new StringBuilder();
            foreach (char c in name.Normalize(NormalizationForm.FormD))
                if (c < 128 && char.IsLetterOrDigit(c)) id.Append(c);
            return id.ToString();
        }

        /// <summary>A DLC never goes in the game's own content, whoever builds it.</summary>
        public void KeepOutOfGame()
        {
            if (Schema == null || !Schema.IncludeInBuild) return;
            Schema.IncludeInBuild = false;
            AssetDatabase.SaveAssetIfDirty(Schema);
        }
    }

    /// <summary>Everything a DLC is made of, to know whether it changed and which games can load it.</summary>
    sealed class VaroniaDlcInputs
    {
        /// <summary>File or setting → its state.</summary>
        public readonly SortedDictionary<string, string> Content = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Script → layout of its saved fields. Changing only the code of a method changes nothing here.</summary>
        public readonly SortedDictionary<string, string> Scripts = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public string[] Tags, Layers;

        /// <summary>What the project says this DLC borrows from the game (VaroniaDlcRegistry.GameNeeds), or null.</summary>
        public string Needs;

        public string Compatibility => Hash(string.Join("\n", new[] { "1", Application.unityVersion, EditorUserBuildSettings.activeBuildTarget.ToString() }
            .Concat(Scripts.Select(s => s.Key + "=" + s.Value)).Concat(Tags).Append("--").Concat(Layers)
            .Concat(string.IsNullOrEmpty(Needs) ? new string[0] : new[] { "needs=" + Needs })));

        public static VaroniaDlcInputs Collect(VaroniaDlcGroup dlc)
        {
            var inputs = new VaroniaDlcInputs();
            foreach (var _ in inputs.Read(dlc)) { }
            return inputs;
        }

        /// <summary>One small step per item, so that a check can be spread over many Editor updates.</summary>
        public IEnumerable<bool> Read(VaroniaDlcGroup dlc)
        {
            ReadProject(dlc);
            Needs = VaroniaDlcRegistry.GameNeeds.TryGetValue(dlc.Id, out var needs) ? needs() : null;
            yield return true;

            var entries = new List<AddressableAssetEntry>();
            foreach (var entry in dlc.Group.entries) entry.GatherAllAssets(entries, true, true, false);
            Content["Addresses"] = Hash(string.Join("\n", entries.OrderBy(e => e.guid, StringComparer.Ordinal).ThenBy(e => e.address, StringComparer.Ordinal)
                .Select(e => e.guid + "|" + e.address + "|" + string.Join(",", e.labels.OrderBy(l => l, StringComparer.Ordinal)))));

            var seen = new HashSet<string>(entries.Select(e => e.AssetPath).Where(p => !string.IsNullOrEmpty(p)));
            var waiting = new Queue<string>(seen);
            while (waiting.Count > 0)
            {
                string path = waiting.Dequeue();
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ReadScript(path);
                else if (!AssetDatabase.IsValidFolder(path))
                {
                    Content[path] = AssetDatabase.GetAssetDependencyHash(path).ToString();
                    foreach (string dependency in AssetDatabase.GetDependencies(path, false))
                        if (seen.Add(dependency)) waiting.Enqueue(dependency);
                }
                yield return true;
            }
        }

        void ReadScript(string path)
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            var type = script != null ? script.GetClass() : null;
            if (type != null) Scripts[type.FullName + ", " + type.Assembly.GetName().Name] = Layout(type);
        }

        static string Layout(Type type) => ContentBuildInterface.CalculatePlayerSerializationHashForType(type, null).ToString();

        /// <summary>Project settings that end up in the bundles, mostly through the choice of shader variants.</summary>
        void ReadProject(VaroniaDlcGroup dlc)
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            var settings = dlc.Group.Settings;
            var schema = dlc.Schema;
            Content["Unity version"] = Application.unityVersion;
            Content["Addressables version"] = PackageVersion(typeof(AddressableAssetSettings)) + " / " + PackageVersion(typeof(UnityEditor.Build.Pipeline.ContentPipeline));
            Content["Group settings"] = string.Join(" ", schema.Compression, schema.BundleMode, schema.InternalIdNamingMode, schema.InternalBundleIdMode,
                schema.IncludeAddressInCatalog, schema.IncludeGUIDInCatalog, schema.IncludeLabelsInCatalog, schema.UseAssetBundleCrc, schema.AssetLoadMode,
                settings.DisableWriteTypeTree, settings.ContiguousBundles, settings.EnableJsonCatalog);
            Content["Player settings"] = string.Join(" ", PlayerSettings.colorSpace, string.Join(",", PlayerSettings.GetGraphicsAPIs(target)),
                PlayerSettings.stereoRenderingPath, PlayerSettings.stripUnusedMeshComponents, PlayerSettings.bakeCollisionMeshes, PlayerSettings.mipStripping);

            string graphics = File.ReadAllText("ProjectSettings/GraphicsSettings.asset");
            Content["Graphics settings"] = Hash(graphics);
            // Only what changes the content: the rest of the quality settings (and the level in use) stays in the game
            Content["Quality settings"] = Hash(string.Join("\n", File.ReadLines("ProjectSettings/QualitySettings.asset")
                .Where(l => Regex.IsMatch(l, "customRenderPipeline|maximumLODLevel|MipmapLimit|textureQuality|excludedTargetPlatforms"))));

            var pipelines = Regex.Matches(graphics, "guid: ([0-9a-f]{32})").Cast<Match>().Select(m => AssetDatabase.GUIDToAssetPath(m.Groups[1].Value)).ToList();
            for (int i = 0; i < QualitySettings.names.Length; i++)
                if (QualitySettings.GetRenderPipelineAssetAt(i) is RenderPipelineAsset asset) pipelines.Add(AssetDatabase.GetAssetPath(asset));
            foreach (string path in AssetDatabase.GetDependencies(pipelines.Where(p => p.EndsWith(".asset")).Distinct().ToArray(), true).Where(p => p.EndsWith(".asset")))
                Content[path] = AssetDatabase.GetAssetDependencyHash(path).ToString();

            Tags = ProjectTags();
            Layers = ProjectLayers();
        }

        static string PackageVersion(Type type) => UnityEditor.PackageManager.PackageInfo.FindForAssembly(type.Assembly)?.version ?? "?";

        static string[] ProjectTags()
        {
            var tags = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]).FindProperty("tags");
            return Enumerable.Range(0, tags.arraySize).Select(i => tags.GetArrayElementAtIndex(i).stringValue).ToArray();
        }

        static string[] ProjectLayers() => Enumerable.Range(0, 32).Select(LayerMask.LayerToName).ToArray();

        /// <summary>Bundles store tags and layers by number: adding one at the end is harmless, moving or renaming one is not.</summary>
        static bool SameNumbers(VaroniaDlcRecord record)
        {
            string[] tags = ProjectTags(), layers = ProjectLayers();
            return record.Tags.Length <= tags.Length && record.Tags.SequenceEqual(tags.Take(record.Tags.Length))
                && record.Layers.Length == layers.Length && record.Layers.Zip(layers, (was, now) => string.IsNullOrEmpty(was) || was == now).All(same => same);
        }

        /// <summary>The game, with the scripts it has now, can load this DLC.</summary>
        public static bool FitsGame(VaroniaDlcRecord record) => record.Unity == Application.unityVersion && SameNumbers(record) && record.Scripts.All(script =>
        {
            var type = Type.GetType(script.Key);
            return type != null && Layout(type) == script.Value;
        });

        /// <summary>Null if nothing changed since that construction, otherwise what did, in a few words.</summary>
        public string ChangesSince(VaroniaDlcRecord record)
        {
            var changed = Changed(Content, record.Content).Select(ShortName).Concat(Changed(Scripts, record.Scripts).Select(s => s.Split(',')[0] + " (saved fields)")).ToList();
            if (!SameNumbers(record)) changed.Add("Tags or layers");
            if (changed.Count == 0) return null;
            string list = string.Join("\n", changed.Take(12));
            return changed.Count > 12 ? list + $"\n… and {changed.Count - 12} more" : list;
        }

        static string ShortName(string path) => path.Contains('/') ? Path.GetFileName(path) : path;

        static IEnumerable<string> Changed(SortedDictionary<string, string> now, List<VaroniaDlcRecord.Line> before)
        {
            var was = before.ToDictionary(l => l.Key, l => l.Value);
            return now.Where(l => !was.TryGetValue(l.Key, out string value) || value != l.Value).Select(l => l.Key).Concat(was.Keys.Where(k => !now.ContainsKey(k)));
        }

        static string Hash(string text) => Hash128.Compute(text).ToString();
    }

    /// <summary>What the builder remembers of the last construction of a DLC. Not delivered.</summary>
    [Serializable]
    sealed class VaroniaDlcRecord
    {
        [Serializable]
        public struct Line { public string Key, Value; }

        public string BuildId, Unity;
        public double Seconds;
        public string[] Tags, Layers;
        public List<Line> Content, Scripts;

        public static List<Line> Lines(SortedDictionary<string, string> source) => source.Select(l => new Line { Key = l.Key, Value = l.Value }).ToList();
    }

    /// <summary>
    /// Library/VaroniaDLC/StandaloneWindows64: DLC/&lt;Id&gt; is the DLC as delivered, &lt;Id&gt;.json and &lt;Id&gt;.link.xml stay here for the builder.
    /// </summary>
    static class VaroniaDlcStore
    {
        public static string Root => "Library/VaroniaDLC/" + EditorUserBuildSettings.activeBuildTarget;
        public static string Delivered(string id) => Root + "/" + VaroniaDlcFormat.Folder + "/" + id;
        public static string Record(string id) => Root + "/" + id + ".json";
        public static string LinkXml(string id) => Root + "/" + id + ".link.xml";

        /// <summary>The last construction of a DLC, if it is complete.</summary>
        public static bool TryRead(string id, out VaroniaDlcManifest manifest, out VaroniaDlcRecord record)
        {
            manifest = null;
            record = null;
            string folder = Delivered(id), manifestPath = folder + "/" + VaroniaDlcFormat.ManifestFile;
            if (!File.Exists(manifestPath) || !File.Exists(Record(id)) || !File.Exists(LinkXml(id))) return false;
            try
            {
                manifest = JsonUtility.FromJson<VaroniaDlcManifest>(File.ReadAllText(manifestPath));
                record = JsonUtility.FromJson<VaroniaDlcRecord>(File.ReadAllText(Record(id)));
            }
            catch (ArgumentException) { return false; } // damaged JSON: as if it had never been built
            return manifest != null && record != null && manifest.BuildId == record.BuildId
                && manifest.Files.All(f => new FileInfo(folder + "/" + f.Name) is var info && info.Exists && info.Length == f.Size);
        }

        public static DateTime BuiltAt(string buildId) =>
            DateTime.TryParseExact(buildId.Split('_')[0], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : default;
    }
}
