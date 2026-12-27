using System;
using System.Collections.Generic;

namespace VaroniaBackOffice
{
    /// <summary>One DLC of the project, as Varonia Build shows it and packs it.</summary>
    public sealed class VaroniaDlcState
    {
        /// <summary>"Zombies": folder DLC/Zombies, archive DLC_Zombies.zip.</summary>
        public string Id;
        public string Name;

        /// <summary>Why it cannot be built, or null.</summary>
        public string Problem;

        /// <summary>False until it has been compared with the project.</summary>
        public bool Checked;
        public bool Built;
        public bool UpToDate;

        /// <summary>What changed since it was built.</summary>
        public string Changes;

        /// <summary>What it needs from the game, as it will be delivered: once rebuilt if it is not up to date.</summary>
        public string Compatibility;

        // The rest describes the last construction, when there is one.
        public string BuildId;
        public DateTime BuiltAt;
        public TimeSpan Duration;
        public long Size;

        /// <summary>Full path of the folder that contains DLC/&lt;Id&gt;.</summary>
        public string Root;
    }

    /// <summary>
    /// Finds and builds the DLCs. Implemented by VboBase.DLC.Editor, which only exists in projects with the Addressables package.
    /// </summary>
    public interface IVaroniaDlcProvider
    {
        /// <summary>The project's DLCs, as last checked. Cheap: the window reads it while drawing.</summary>
        IReadOnlyList<VaroniaDlcState> Dlcs { get; }

        /// <summary>Compares the DLCs with the project little by little, without freezing the Editor.</summary>
        void RequestCheck();

        /// <summary>Same comparison, done when it returns.</summary>
        void CheckNow();

        /// <summary>Builds one DLC and returns when it is done. Throws if it fails, OperationCanceledException if the user stops it.</summary>
        void Build(string id);
    }

    public static class VaroniaDlcRegistry
    {
        static readonly VaroniaDlcState[] none = new VaroniaDlcState[0];

        public static IVaroniaDlcProvider Provider;

        /// <summary>Raised with the DLC's ID just before it is built, so that the project can prepare its files. An exception cancels the construction.</summary>
        public static event Action<string> BeforeBuild;

        /// <summary>Raised once the construction is over, successful or not.</summary>
        public static event Action<string> AfterBuild;

        /// <summary>
        /// By DLC ID: text describing what this DLC borrows from the game besides scripts. When it changes, the DLC needs a new build of the game.
        /// </summary>
        public static readonly Dictionary<string, Func<string>> GameNeeds = new Dictionary<string, Func<string>>();

        public static void RaiseBeforeBuild(string id) { if (BeforeBuild != null) BeforeBuild(id); }
        public static void RaiseAfterBuild(string id) { if (AfterBuild != null) AfterBuild(id); }

        /// <summary>Empty in a project without DLCs: Varonia Build then behaves exactly as if they did not exist.</summary>
        public static IReadOnlyList<VaroniaDlcState> Dlcs => Provider != null ? Provider.Dlcs : none;
    }
}
