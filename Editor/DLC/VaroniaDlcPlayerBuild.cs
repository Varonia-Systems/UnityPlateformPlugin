using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;
using UnityEngine;

namespace VaroniaBackOffice
{
    /// <summary>
    /// Any Windows build of the game, from Varonia Build or not: keeps the DLCs out of it and writes in it the list of those it can load.
    /// </summary>
    sealed class VaroniaDlcPlayerBuild : BuildPlayerProcessor
    {
        public override int callbackOrder => 0; // before Addressables copies its content into the game

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            if (context.BuildPlayerOptions.target != BuildTarget.StandaloneWindows64 || !VaroniaDlcGroup.PlatformSupported) return;
            var dlcs = VaroniaDlcGroup.FindAll();
            if (dlcs.Count == 0) return;

            foreach (var dlc in dlcs) dlc.KeepOutOfGame();
            VaroniaDlcGameContent.Prepare(AddressableAssetSettingsDefaultObject.Settings, dlcs);

            var accepted = new VaroniaAcceptedDlcs { DLC = Accepted(dlcs).Select(d => new VaroniaAcceptedDlc { Id = d.Id, Compatibility = d.Compatibility }).ToList() };
            foreach (var dlc in dlcs.Where(d => accepted.DLC.All(a => a.Id != d.Id)))
                Debug.LogWarning($"[DLC] {dlc.Name} is not built, or its scripts have changed since: this build of the game will ignore it.");
            Directory.CreateDirectory(VaroniaDlcStore.Root);
            string list = Path.GetFullPath(VaroniaDlcStore.Root + "/" + VaroniaDlcFormat.AcceptedFile);
            File.WriteAllText(list, JsonUtility.ToJson(accepted, true));
            context.AddAdditionalPathToStreamingAssets(list, VaroniaDlcFormat.AcceptedFile);
        }

        internal static List<VaroniaDlcManifest> Accepted(List<VaroniaDlcGroup> dlcs)
        {
            var accepted = new List<VaroniaDlcManifest>();
            foreach (var dlc in dlcs)
                if (dlc.Problem == null && VaroniaDlcStore.TryRead(dlc.Id, out var manifest, out var record) && VaroniaDlcInputs.FitsGame(record)) accepted.Add(manifest);
            return accepted;
        }
    }

    /// <summary>The game only keeps the code it uses: this adds what the DLCs use.</summary>
    sealed class VaroniaDlcLinkXml : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            if (data.target != BuildTarget.StandaloneWindows64 || !VaroniaDlcGroup.PlatformSupported) return string.Empty;
            var accepted = VaroniaDlcPlayerBuild.Accepted(VaroniaDlcGroup.FindAll());
            if (accepted.Count == 0) return string.Empty;

            var assemblies = accepted.SelectMany(d => XDocument.Load(VaroniaDlcStore.LinkXml(d.Id)).Root.Elements("assembly")).GroupBy(a => (string)a.Attribute("fullname"));
            var merged = new XDocument(new XElement("linker", assemblies.Select(a =>
                new XElement("assembly", a.First().Attributes(), a.Elements().GroupBy(t => (string)t.Attribute("fullname")).Select(t => t.First())))));
            string path = Path.GetFullPath(VaroniaDlcStore.Root + "/link.xml");
            merged.Save(path);
            return path;
        }
    }
}
