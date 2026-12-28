using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace VaroniaBackOffice
{
    /// <summary>
    /// The DLC part of Varonia Build: its card, and the archives DLC_&lt;Id&gt;.zip delivered beside Game.zip.
    /// Nothing here runs in a project without DLCs.
    /// </summary>
    public partial class VaroniaBuild
    {
        // The ones left out, so that a new DLC is joined by default
        [SerializeField] List<string> dlcsLeftOut = new List<string>();

        // ─── Card ────────────────────────────────────────────────────────────────

        void OnFocus()
        {
            if (VaroniaDlcRegistry.Provider != null && !PipelineBusy) VaroniaDlcRegistry.Provider.RequestCheck();
        }

        void DrawDlcCard()
        {
            var dlcs = VaroniaDlcRegistry.Dlcs;
            if (dlcs.Count == 0) return;

            GUILayout.Space(8);
            DrawCard(() =>
            {
                DrawSectionLabel("DLC");
                EditorGUILayout.Space(4);
                DrawDivider();
                EditorGUILayout.Space(6);
                foreach (var dlc in dlcs) DrawDlc(dlc);
            }, colTextMuted);
        }

        void DrawDlc(VaroniaDlcState dlc)
        {
            bool join = !dlcsLeftOut.Contains(dlc.Name);
            var option = new GUIContent("DLC " + dlc.Name, $"Deliver this DLC with the game, in {VaroniaDlcFormat.Archive(dlc.Id)}.");
            if (DrawSwitch(option, join) != join)
            {
                if (join) dlcsLeftOut.Add(dlc.Name);
                else dlcsLeftOut.Remove(dlc.Name);
            }

            string text, details = "";
            Color color = colWarn;
            string last = dlc.Built ? $"Built {dlc.BuiltAt:g} · {EditorUtility.FormatBytes(dlc.Size)}" : "";
            if (dlc.Problem != null) { text = dlc.Problem; color = colError; }
            else if (!dlc.Checked) { text = "Checking…"; color = colTextSecond; }
            else if (!dlc.Built) text = "Never built" + (join ? " · will be built first" : "");
            else if (dlc.UpToDate) { text = "Up to date · " + last; color = colAccent; }
            else
            {
                text = "Modified" + (join ? " · will be rebuilt first" : "");
                details = $"{last}\nThe last build took {Duration(dlc.Duration)}.\n\nChanged since:\n{dlc.Changes}";
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(text, details), new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, normal = { textColor = color } });
            using (new EditorGUI.DisabledScope(PipelineBusy || !dlc.Checked || dlc.Problem != null || dlc.UpToDate))
                if (GUILayout.Button(new GUIContent("Build DLC", "Build only this DLC now."), EditorStyles.miniButton, GUILayout.Width(70)))
                    EditorApplication.delayCall += () => BuildDlcAlone(dlc);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4);
        }

        static string Duration(TimeSpan time) =>
            time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes:00}" : time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min" : $"{time.Seconds} s";

        // ─── Preparation ─────────────────────────────────────────────────────────

        /// <summary>Chooses the DLCs of this job and refuses early what could not work at the end of a long build.</summary>
        static void SelectDlcs(BuildJob job, VaroniaBuild window)
        {
            job.Dlcs = new VaroniaDlcState[0];
            job.ProjectHasDlcs = window != null && job.Target == BuildTarget.StandaloneWindows64 && VaroniaDlcRegistry.Dlcs.Count > 0;
            // Copy to Server alone republishes Game.zip with the DLCs it was packed with
            if (!job.ProjectHasDlcs || !job.Build && !job.Zip) return;

            try
            {
                EditorUtility.DisplayProgressBar("Varonia Build", "Checking the DLCs…", 0.5f);
                VaroniaDlcRegistry.Provider.CheckNow();
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            job.Dlcs = VaroniaDlcRegistry.Dlcs.Where(dlc => !window.dlcsLeftOut.Contains(dlc.Name)).ToArray();
            foreach (var dlc in job.Dlcs)
                if (dlc.Problem != null) throw new InvalidOperationException($"DLC {dlc.Name}: {dlc.Problem}");
            if (!job.Build) CheckGameAccepts(job);
        }

        static void CheckGameAccepts(BuildJob job)
        {
            if (job.Dlcs.Length == 0) return;
            string list = Path.Combine(job.Directory, job.ProductName + "_Data", "StreamingAssets", VaroniaDlcFormat.AcceptedFile);
            var accepted = File.Exists(list) ? JsonUtility.FromJson<VaroniaAcceptedDlcs>(File.ReadAllText(list)).DLC : new List<VaroniaAcceptedDlc>();
            foreach (var dlc in job.Dlcs)
                if (!accepted.Exists(a => a.Id == dlc.Id && a.Compatibility == dlc.Compatibility))
                    throw new InvalidOperationException($"The game in {job.Directory} cannot load the current DLC {dlc.Name}. " +
                        (job.Build ? "See the Console." : "Enable Build to build the game again, or leave this DLC out."));
        }

        static string DlcSummary(BuildJob job)
        {
            string text = "";
            foreach (var dlc in job.Dlcs)
                text += $"\nDLC {dlc.Name}: " + (dlc.UpToDate ? "up to date, reused" : dlc.Built ? $"modified, rebuilt first (last time: {Duration(dlc.Duration)})" : "never built, built first");
            return text;
        }

        // ─── Construction ────────────────────────────────────────────────────────

        static async Task BuildDlcs(BuildJob job)
        {
            PipelineTimings.DlcTimer.Start();
            for (int i = 0; i < job.Dlcs.Length; i++)
                if (!job.Dlcs[i].UpToDate) job.Dlcs[i] = await BuildDlc(job.Dlcs[i]);
            PipelineTimings.DlcTimer.Stop();
        }

        static Task<VaroniaDlcState> BuildDlc(VaroniaDlcState dlc)
        {
            var result = new TaskCompletionSource<VaroniaDlcState>(TaskCreationOptions.RunContinuationsAsynchronously);
            Buildwindows.SetState("DLC " + dlc.Name.ToUpperInvariant(), "Building the content of the DLC…", 0f, indeterminate: true);
            Buildwindows.ShowWindow(large: true);
            EditorApplication.delayCall += () =>
            {
                try
                {
                    Buildwindows.YieldToUnityProgress();
                    VaroniaDlcRegistry.Provider.Build(dlc.Id);
                    var built = VaroniaDlcRegistry.Dlcs.First(d => d.Id == dlc.Id);
                    if (!built.UpToDate) throw new InvalidOperationException($"DLC {dlc.Name} changed while it was being built:\n{built.Changes}");
                    result.SetResult(built);
                }
                catch (Exception e)
                {
                    result.SetException(e);
                }
                finally
                {
                    Buildwindows.EndYieldToUnityProgress();
                }
            };
            return result.Task;
        }

        static async void BuildDlcAlone(VaroniaDlcState dlc)
        {
            string last = dlc.Built ? $"\nThe last build took {Duration(dlc.Duration)}." : "";
            if (PipelineBusy || !EditorUtility.DisplayDialog("Varonia Build", $"Build the DLC {dlc.Name} now? Unity cannot be used meanwhile.{last}", "Start", "Cancel")) return;

            pipelineRunning = true;
            EditorApplication.LockReloadAssemblies();
            try
            {
                await BuildDlc(dlc);
                PlaySuccess();
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[VaroniaBuild] DLC build canceled.");
            }
            catch (Exception e)
            {
                OnPipelineFault("DLC", e);
                PlayFailure();
                Buildwindows.CloseWindow();
                EditorUtility.DisplayDialog("Varonia Build · DLC", e.Message, "OK");
            }
            finally
            {
                pipelineRunning = false;
                Buildwindows.CloseWindow();
                EditorApplication.UnlockReloadAssemblies();
            }
        }

        // ─── Delivery ────────────────────────────────────────────────────────────

        /// <summary>Puts the DLCs beside the local build, as on a station, and lists them in version.json.</summary>
        static void InstallDlcs(BuildJob job)
        {
            foreach (var dlc in job.Dlcs)
                VaroniaBuildArtifacts.InstallDlcFolder(Path.Combine(dlc.Root, VaroniaDlcFormat.Folder, dlc.Id), Path.Combine(job.Directory, VaroniaDlcFormat.Folder, dlc.Id));
            VaroniaBuildArtifacts.RemoveOtherDlcs(job.Directory, job.Dlcs.Select(dlc => dlc.Id).ToArray());

            string path = Path.Combine(job.Directory, "version.json");
            if (!File.Exists(path))
            {
                if (job.Dlcs.Length == 0) return;
                throw new FileNotFoundException("version.json is missing from the build folder. Enable Build to build the game again.", path);
            }

            var version = JObject.Parse(File.ReadAllText(path));
            version.Remove("DLC");
            if (job.Dlcs.Length > 0)
                version["DLC"] = new JArray(job.Dlcs.Select(dlc => new JObject
                {
                    ["Id"] = dlc.Id,
                    ["Name"] = dlc.Name,
                    ["Archive"] = VaroniaDlcFormat.Archive(dlc.Id),
                    ["BuildId"] = dlc.BuildId,
                    ["Compatibility"] = dlc.Compatibility,
                    ["Size"] = dlc.Size
                }));

            string staging = CreatePackagingDirectory(job.Directory);
            try
            {
                string file = Path.Combine(staging, "version.json");
                File.WriteAllText(file, version.ToString(Formatting.Indented));
                VaroniaBuildArtifacts.ReplaceFile(file, path);
            }
            finally
            {
                VaroniaBuildArtifacts.CleanStaging(staging);
            }
        }

        static async Task ZipDlcs(BuildJob job)
        {
            PipelineTimings.ZipTimer.Start();
            string staging = await Task.Run(() => CreatePackagingDirectory(job.Directory));
            try
            {
                foreach (var dlc in job.Dlcs)
                {
                    string name = VaroniaDlcFormat.Archive(dlc.Id), archive = Path.Combine(job.Directory, name), staged = Path.Combine(staging, name);
                    Buildwindows.SetState("PACKAGING", $"Checking {name}…", 0f, true);
                    if (await Task.Run(() => VaroniaBuildArtifacts.IsDlcArchive(archive, dlc.Id, dlc.BuildId))) continue;

                    await RunZip(job.SevenZipPath, dlc.Root, $"a -tzip -bsp1 -bso0 \"{staged}\" \"{VaroniaDlcFormat.Folder}\\{dlc.Id}\"", 0f, 0.85f, $"Compressing {name}…");
                    if (job.VerifyZip)
                        await RunZip(job.SevenZipPath, dlc.Root, $"t -bso0 \"{staged}\"", 0.85f, 1f, $"Verifying {name}…");
                    await Task.Run(() =>
                    {
                        if (!VaroniaBuildArtifacts.IsDlcArchive(staged, dlc.Id, dlc.BuildId)) throw new InvalidDataException(name + " is incomplete.");
                        VaroniaBuildArtifacts.ReplaceFile(staged, archive);
                    });
                }
            }
            finally
            {
                await Task.Run(() => VaroniaBuildArtifacts.CleanStaging(staging));
                PipelineTimings.ZipTimer.Stop();
            }
        }
    }
}
