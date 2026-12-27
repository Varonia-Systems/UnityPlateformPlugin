using System;
using System.Collections.Generic;
using UnityEngine.Scripting;

namespace VaroniaBackOffice
{
    /// <summary>
    /// Names and files shared by Varonia Build, which makes the DLCs, and by the game, which loads them.
    /// A DLC is the folder DLC/&lt;Id&gt; beside the executable: dlc.json, an Addressables catalog and its bundles.
    /// </summary>
    public static class VaroniaDlcFormat
    {
        public const string Folder = "DLC";
        public const string ManifestFile = "dlc.json";

        /// <summary>In the game's StreamingAssets: the DLCs this build of the game can load.</summary>
        public const string AcceptedFile = "VaroniaDLC.json";

        public const string ArchivePrefix = "DLC_";
        public static string Archive(string id) => ArchivePrefix + id + ".zip";

        /// <summary>Stands for the DLC's folder in its catalog. Each station fills it in when the game starts.</summary>
        public static string PathVariable(string id) => "VaroniaDLC_" + id;
    }

    /// <summary>dlc.json, delivered with the DLC.</summary>
    [Serializable, Preserve]
    public sealed class VaroniaDlcManifest
    {
        public string Id;
        public string Name;

        /// <summary>Different for each construction of the DLC. Starts with its date.</summary>
        public string BuildId;

        /// <summary>What the DLC needs from the game. A game loads the DLC only if it was built with the same value.</summary>
        public string Compatibility;

        public string Catalog;
        public List<VaroniaDlcFile> Files = new List<VaroniaDlcFile>();
    }

    [Serializable, Preserve]
    public sealed class VaroniaDlcFile
    {
        public string Name;
        public long Size;
    }

    /// <summary>VaroniaDLC.json, inside the game.</summary>
    [Serializable, Preserve]
    public sealed class VaroniaAcceptedDlcs
    {
        public List<VaroniaAcceptedDlc> DLC = new List<VaroniaAcceptedDlc>();
    }

    [Serializable, Preserve]
    public sealed class VaroniaAcceptedDlc
    {
        public string Id;
        public string Compatibility;
    }
}
