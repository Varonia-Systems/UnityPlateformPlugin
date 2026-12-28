using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.SceneManagement;

// ─── Build hooks ─────────────────────────────────────────────────────────────

class BuildProcessor : IPreprocessBuildWithReport, IPostBuildPlayerScriptDLLs, IProcessSceneWithReport, IPreprocessShaders
{
    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        VaroniaBackOffice.Buildwindows.ReportUnityMilestone("PREPARATION", "Preparing the Unity player…");
        IncrementVersion.Increment();
    }

    public void OnPostBuildPlayerScriptDLLs(BuildReport report)
    {
        VaroniaBackOffice.Buildwindows.ReportUnityMilestone("SCRIPTS", "Player scripts compiled.");
    }

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report != null)
            VaroniaBackOffice.Buildwindows.ReportUnityMilestone("SCENES", "Processing " + scene.name);
    }

    public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> variants)
    {
        VaroniaBackOffice.Buildwindows.ReportUnityShaderMilestone();
    }
}

class BuildProcessor_2 : IPostprocessBuildWithReport
{
    public int callbackOrder => 0;
    public void OnPostprocessBuild(BuildReport report)
    {
        VaroniaBackOffice.Buildwindows.ReportUnityMilestone("FINALISATION", "Post-processing the Unity player…");
        VaroniaBackOffice.VaroniaBuild.RecordBuildReport(report);
    }
}

public class IncrementVersion
{
    public static void Increment()
    {
        PlayerSettings.bundleVersion = DateTime.Now.ToString("yyyy.MM.dd HH:mm");
        UnityEngine.Debug.Log("New version : " + PlayerSettings.bundleVersion);
    }
}

// ─────────────────────────────────────────────────────────────────────────────

namespace VaroniaBackOffice
{
    // ═════════════════════════════════════════════════════════════════════════
    //  BuildMessage
    // ═════════════════════════════════════════════════════════════════════════

    [Serializable]
    public struct BuildMessage
    {
        public LogType Type;
        public string  Content;
        public string  File;
        public int     Line;

        public bool IsError   => Type == LogType.Error || Type == LogType.Exception;
        public bool IsWarning => Type == LogType.Warning;
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  PipelineTimings — chrono de chaque étape
    // ═════════════════════════════════════════════════════════════════════════

    public static class PipelineTimings
    {
        public static readonly Stopwatch DlcTimer   = new Stopwatch();
        public static readonly Stopwatch BuildTimer = new Stopwatch();
        public static readonly Stopwatch ZipTimer   = new Stopwatch();
        public static readonly Stopwatch CopyTimer  = new Stopwatch();

        public static void ResetAll()
        {
            DlcTimer.Reset();
            BuildTimer.Reset();
            ZipTimer.Reset();
            CopyTimer.Reset();
        }

        public static string Format(Stopwatch sw)
        {
            if (!sw.IsRunning && sw.ElapsedMilliseconds == 0) return "—";
            var ts = sw.Elapsed;
            if (ts.TotalMinutes >= 1) return $"{(int)ts.TotalMinutes}m {ts.Seconds}s";
            return $"{ts.Seconds}.{ts.Milliseconds / 100}s";
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  BuildReportExtractor
    // ═════════════════════════════════════════════════════════════════════════

    public static class BuildReportExtractor
    {
        public static List<BuildMessage> Extract(BuildReport report)
        {
            var messages = new List<BuildMessage>();
            if (report == null) return messages;

            foreach (var step in report.steps)
            {
                foreach (var msg in step.messages)
                {
                    if (msg.type != LogType.Error &&
                        msg.type != LogType.Exception &&
                        msg.type != LogType.Warning)
                        continue;

                    var bm = new BuildMessage
                    {
                        Type    = msg.type,
                        Content = msg.content ?? "",
                        File    = "",
                        Line    = 0,
                    };

                    ParseFileAndLine(msg.content, out bm.File, out bm.Line);
                    messages.Add(bm);
                }
            }

            return messages;
        }

        static void ParseFileAndLine(string content, out string file, out int line)
        {
            file = "";
            line = 0;
            if (string.IsNullOrEmpty(content)) return;

            int parenOpen = content.IndexOf('(');
            if (parenOpen < 0) return;

            int parenClose = content.IndexOf(')', parenOpen);
            if (parenClose < 0) return;

            int colonAfter = content.IndexOf(':', parenClose);
            if (colonAfter < 0) return;

            file = content.Substring(0, parenOpen).Trim();

            string lineCol = content.Substring(parenOpen + 1, parenClose - parenOpen - 1);
            string[] parts = lineCol.Split(',');
            if (parts.Length >= 1)
                int.TryParse(parts[0].Trim(), out line);
        }

        public static void LogToConsole(BuildReport report, List<BuildMessage> messages)
        {
            int errors   = messages.Count(m => m.IsError);
            int warnings = messages.Count(m => m.IsWarning);

            string summary = report.summary.result == BuildResult.Failed
                ? $"[VaroniaBuild] ❌ Build failed — {errors} error(s), {warnings} warning(s)"
                : $"[VaroniaBuild] ✅ Build succeeded — {warnings} warning(s)";

            if (report.summary.result == BuildResult.Failed)
                UnityEngine.Debug.LogError(summary);
            else if (warnings > 0)
                UnityEngine.Debug.LogWarning(summary);
            else
                UnityEngine.Debug.Log(summary);

            foreach (var msg in messages.Where(m => m.IsError))
            {
                string loc = !string.IsNullOrEmpty(msg.File) ? $"{msg.File}:{msg.Line}" : "unknown";
                UnityEngine.Debug.LogError($"  ● [{loc}] {msg.Content}");
            }

            int warnCount = 0;
            foreach (var msg in messages.Where(m => m.IsWarning))
            {
                if (warnCount++ >= 20)
                {
                    UnityEngine.Debug.LogWarning($"  … and {warnings - 20} more warning(s).");
                    break;
                }
                UnityEngine.Debug.LogWarning($"  ▲ {msg.Content}");
            }

            if (report.summary.result == BuildResult.Succeeded)
            {
                double sizeMB = report.summary.totalSize / (1024.0 * 1024.0);
                var    dur    = report.summary.totalTime;
                UnityEngine.Debug.Log($"[VaroniaBuild] 📦 Size: {sizeMB:F1} MB — Duration: {dur.Minutes}m {dur.Seconds}s");
            }
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  ChangelogEntry — historique des changelogs précédents
    // ═════════════════════════════════════════════════════════════════════════

    [Serializable]
    public struct ChangelogEntry
    {
        public string Date;
        public string Version;
        public string Type;     // RELEASE / BETA / LTS
        public string Added;
        public string Changed;
        public string Fixed;
        public string Removed;
        public string Notes;

        public bool IsEmpty => string.IsNullOrEmpty(Added) && string.IsNullOrEmpty(Changed)
                            && string.IsNullOrEmpty(Fixed) && string.IsNullOrEmpty(Removed)
                            && string.IsNullOrEmpty(Notes);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  VaroniaBuild — fenêtre principale
    // ═════════════════════════════════════════════════════════════════════════

    public partial class VaroniaBuild : EditorWindow
    {
        // ─── State ────────────────────────────────────────────────────────────────
        [SerializeField] public bool   BetaVersion   = false;
        [SerializeField] public bool   LTS           = false;
        [SerializeField] public bool   Normal        = true;
        [SerializeField] public bool   CopyToServer  = true;
        [SerializeField] public bool   SkipBuild     = false;
        [SerializeField] public bool   ZipBuild      = true;
        [SerializeField] public bool   DontOverwriteSameDay = false;
        [SerializeField] bool createWindowsShortcut;
        [SerializeField] List<WindowsBuildShortcut> windowsShortcuts = new List<WindowsBuildShortcut>();
        bool BuildEnabled
        {
            get => !SkipBuild;
            set => SkipBuild = !value;
        }

        [SerializeField] string windowSession;
        const string EditorSessionKey = "VaroniaBuild.EditorSession";
        bool showAdvancedOptions;
        Vector2 settingsScroll;
        const float TwoColumnWidth = 840f;
        const float BuildLogoSize = 56f;
        static readonly Vector2 DefaultWindowSize = new Vector2(1000f, 620f);

        // Chemin final propre au projet et à cette machine. Les projets existants héritent de la racine VBO.
        const string BuildDirectoryKey = "VaroniaBuild.OutputDirectory";
        internal static string DefaultBuildDirectory
        {
            get
            {
                string selected = EditorUserSettings.GetConfigValue(BuildDirectoryKey);
                if (!string.IsNullOrEmpty(selected)) return selected;
                string root = EditorPrefs.GetString("VBO_BuildPath");
                return string.IsNullOrEmpty(root) ? "" : Path.Combine(root, Application.productName);
            }
        }

        // ── Changelog par catégories ──
        [SerializeField] public string ChangelogAdded   = "";
        [SerializeField] public string ChangelogChanged = "";
        [SerializeField] public string ChangelogFixed   = "";
        [SerializeField] public string ChangelogRemoved = "";
        [SerializeField] public string ChangelogNotes   = "";

        // ── Historique des changelogs ──
        [SerializeField] public List<ChangelogEntry> ChangelogHistory = new List<ChangelogEntry>();
        bool _showHistory = false;
        Vector2 _scrollHistory;

        // ─── Build report data ────────────────────────────────────────────────────
        public static List<BuildMessage> LastBuildMessages;
        public static BuildReport        LastBuildReport;
        static bool pipelineRunning;
        Vector2 _scrollLog;

        // ── Style cache ──
        static bool     stylesBuilt;
        static GUIStyle headerStyle;
        static GUIStyle sectionStyle;
        static GUIStyle switchLabelStyle;
        static readonly GUIContent buildOption = new GUIContent("Build", "Build the game in the local output folder.");
        static readonly GUIContent zipOption = new GUIContent("Zip", "Package the build as a ZIP archive.");
        static readonly GUIContent copyOption = new GUIContent("Copy to Server", "Copy the archives to the build server.");
        static readonly GUIContent keepBuildsOption = new GUIContent("Keep same-day builds", "Append .1, .2, .3, and so on to successive server copies.");
        static readonly GUIContent shortcutOption = new GUIContent("Create Windows shortcuts", "Create the listed shortcuts alongside the executable.");
        static GUIStyle cardStyle;
        static GUIStyle buttonStyle;
        static GUIStyle tagStyle;
        static GUIStyle changelogStyle;
        static GUIStyle buildTypeBtnOff;
        static GUIStyle buildTypeBtnOn;

        // ── Colors ──
        static readonly Color colBg          = new Color(0.11f, 0.11f, 0.14f, 1f);
        static readonly Color colCard        = new Color(0.15f, 0.15f, 0.19f, 1f);
        static readonly Color colAccent      = new Color(0.30f, 0.85f, 0.65f, 1f);
        static readonly Color colAccentDim   = new Color(0.30f, 0.85f, 0.65f, 0.15f);
        static readonly Color colWarn        = new Color(1f,    0.75f, 0.30f, 1f);
        static readonly Color colWarnDim     = new Color(1f,    0.75f, 0.30f, 0.12f);
        static readonly Color colError       = new Color(1f,    0.40f, 0.40f, 1f);
        static readonly Color colErrorDim    = new Color(1f,    0.40f, 0.40f, 0.15f);
        static readonly Color colTextPrimary = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color colTextSecond  = new Color(0.55f, 0.55f, 0.62f, 1f);
        static readonly Color colTextMuted   = new Color(0.40f, 0.40f, 0.47f, 1f);
        static readonly Color colDivider     = new Color(1f,    1f,    1f,    0.06f);
        static readonly Color colBtnNormal   = new Color(0.22f, 0.22f, 0.28f, 1f);
        static readonly Color colBtnHover    = new Color(0.28f, 0.28f, 0.35f, 1f);

        // ── Textures ──
        static Texture2D texBtn, texBtnHover, texAccentSolid, texWarnSolid, texChangelogBg, texTypeOff, texTypeOn;
        private static Texture2D _cachedPillTex;
        private static Color _cachedPillCol;
        private static Texture2D _cachedBuildNormalTex, _cachedBuildHoverTex, _cachedBuildActiveTex;
        private static Color _cachedBuildCol;
        private static Texture2D _cachedFolderTex;

#if VBO_ADVANCED
        [MenuItem("Varonia/Build Menu")]
#endif
        public static void ShowWindow()
        {
            var w = GetWindow<VaroniaBuild>("Varonia Build");
            w.titleContent = new GUIContent("Varonia Build");
        }

        void OnInspectorUpdate() => Repaint();

        protected void OnEnable()
        {
            stylesBuilt = false;
            string key = Application.productName + "Build";
            bool firstOpen = !EditorPrefs.HasKey(key);
            // Une fenêtre ouverte garde ses étapes pendant une recompilation des scripts.
            string session = SessionState.GetString(EditorSessionKey, "");
            if (string.IsNullOrEmpty(session))
            {
                session = Guid.NewGuid().ToString("N");
                SessionState.SetString(EditorSessionKey, session);
            }
            var steps = windowSession == session ? (BuildEnabled, ZipBuild, CopyToServer) : (true, true, true);
            LoadSettings(EditorPrefs.GetString(key, JsonUtility.ToJson(this, false)));
            (BuildEnabled, ZipBuild, CopyToServer) = steps;
            windowSession = session;
            bool hadFixedPortraitSize = maxSize == new Vector2(620f, 960f);
            maxSize = new Vector2(10000f, 10000f);
            minSize = new Vector2(440f, 360f);
            if (firstOpen || hadFixedPortraitSize) EditorApplication.delayCall += SetInitialWindowSize;
        }

        void LoadSettings(string json)
        {
            JsonUtility.FromJsonOverwrite(json, this);
            var settings = JObject.Parse(json);
            if (settings["windowsShortcuts"] == null && settings["shortcutArguments"] is JValue previous)
                windowsShortcuts = new List<WindowsBuildShortcut>
                {
                    new WindowsBuildShortcut(Application.productName + " (options)", (string)previous ?? "")
                };
        }

        void SetInitialWindowSize()
        {
            if (!this || IsDocked() || maximized) return;
            Vector2 center = position.center;
            Rect screen = UnityEditorInternal.InternalEditorUtility.GetBoundsOfDesktopAtPoint(center);
            float width = Mathf.Min(DefaultWindowSize.x, screen.width - 24f);
            float height = Mathf.Min(DefaultWindowSize.y, screen.height - 48f);
            float x = Mathf.Clamp(center.x - width / 2f, screen.xMin + 12f, screen.xMax - width - 12f);
            float y = Mathf.Clamp(center.y - height / 2f, screen.yMin + 24f, screen.yMax - height - 24f);
            position = new Rect(x, y, width, height);
        }

        // EditorWindow.docked n'est public qu'à partir de Unity 2020.1 (internal avant).
        bool IsDocked()
        {
#if UNITY_2020_1_OR_NEWER
            return docked;
#else
            var prop = typeof(EditorWindow).GetProperty("docked",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return prop != null && prop.GetValue(this, null) is bool isDocked && isDocked;
#endif
        }

        protected void OnDisable()
        {
            EditorApplication.delayCall -= SetInitialWindowSize;
            EditorPrefs.SetString(Application.productName + "Build", JsonUtility.ToJson(this, false));
        }

        // ── Texture helpers ──────────────────────────────────────────────────────

        // Appelés DEPUIS le rendu (OnGUI) : sans cache, chaque repaint allouait de nouvelles
        // Texture2D en HideAndDontSave, jamais libérées. On mémoïse par paramètres.
        struct TexKey : IEquatable<TexKey>
        {
            public int W, H, R; public Color C;
            public bool Equals(TexKey o) => W == o.W && H == o.H && R == o.R && C == o.C;
            public override bool Equals(object o) => o is TexKey k && Equals(k);
            public override int GetHashCode() => ((W * 397 ^ H) * 397 ^ R) * 397 ^ C.GetHashCode();
        }
        static readonly Dictionary<TexKey, Texture2D> _texCache = new Dictionary<TexKey, Texture2D>();

        static Texture2D MakeTex(Color col)
        {
            var key = new TexKey { W = 1, H = 1, R = -1, C = col };
            if (_texCache.TryGetValue(key, out var cached) && cached != null) return cached;
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, col);
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            _texCache[key] = t;
            return t;
        }

        static Texture2D MakeRoundedTex(int w, int h, Color col, int radius)
        {
            var key = new TexKey { W = w, H = h, R = radius, C = col };
            if (_texCache.TryGetValue(key, out var cached) && cached != null) return cached;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color clear = new Color(0, 0, 0, 0);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool inside = true;
                    if      (x < radius      && y < radius)
                        inside = new Vector2(x - radius,            y - radius).magnitude           <= radius;
                    else if (x >= w - radius && y < radius)
                        inside = new Vector2(x - (w - radius - 1),  y - radius).magnitude           <= radius;
                    else if (x < radius      && y >= h - radius)
                        inside = new Vector2(x - radius,            y - (h - radius - 1)).magnitude <= radius;
                    else if (x >= w - radius && y >= h - radius)
                        inside = new Vector2(x - (w - radius - 1),  y - (h - radius - 1)).magnitude <= radius;
                    t.SetPixel(x, y, inside ? col : clear);
                }
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            _texCache[key] = t;
            return t;
        }

        /// <summary>Point de sortie unique des étapes async du pipeline : trace l'erreur, libère
        /// la barre de progression et affiche l'échec dans la fenêtre de build au lieu de la figer.</summary>
        static void OnPipelineFault(string step, Exception e)
        {
            EditorUtility.ClearProgressBar();
            UnityEngine.Debug.LogError($"[VaroniaBuild] Step '{step}' failed: {e}");
            try { Buildwindows.SetState("ERROR", $"{step} : {e.Message}", 1f); } catch { /* fenêtre absente */ }
        }

        // ── Style builder ─────────────────────────────────────────────────────────

        void BuildStyles()
        {
            if (stylesBuilt) return;
            stylesBuilt = true;

            if (texBtn == null) texBtn = MakeRoundedTex(32, 32, colBtnNormal, 5);
            if (texBtnHover == null) texBtnHover = MakeRoundedTex(32, 32, colBtnHover, 5);
            if (texAccentSolid == null) texAccentSolid = MakeRoundedTex(32, 32, colAccent, 5);
            if (texWarnSolid == null) texWarnSolid = MakeRoundedTex(32, 32, colWarn, 5);
            if (texChangelogBg == null) texChangelogBg = MakeTex(new Color(0.10f, 0.10f, 0.13f, 1f));
            if (texTypeOff == null) texTypeOff = MakeRoundedTex(32, 32, new Color(0.19f, 0.19f, 0.25f, 1f), 6);
            if (texTypeOn == null) texTypeOn = MakeRoundedTex(32, 32, colAccentDim, 6);

            headerStyle = new GUIStyle
            {
                fontSize  = 20,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal    = { textColor = colTextPrimary },
                padding   = new RectOffset(0, 0, 0, 0),
            };

            tagStyle = new GUIStyle
            {
                fontSize  = 9,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal    = { textColor = colAccent, background = MakeRoundedTex(32, 32, colAccentDim, 6) },
                padding   = new RectOffset(8, 8, 3, 3),
                margin    = new RectOffset(0, 4, 0, 0),
                border    = new RectOffset(6, 6, 6, 6),
            };

            sectionStyle = new GUIStyle
            {
                fontSize  = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                normal    = { textColor = colTextSecond },
            };

            switchLabelStyle = new GUIStyle(EditorStyles.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = colTextPrimary },
                padding = new RectOffset(0, 46, 0, 0),
                clipping = TextClipping.Clip,
            };

            cardStyle = new GUIStyle { padding = new RectOffset(12, 12, 10, 10), stretchWidth = true };

            buttonStyle = new GUIStyle
            {
                fontSize  = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal    = { textColor = colTextPrimary, background = texBtn },
                hover     = { textColor = Color.white,   background = texBtnHover },
                active    = { textColor = Color.white,   background = texAccentSolid },
                padding   = new RectOffset(16, 16, 8, 8),
                margin    = new RectOffset(2, 2, 2, 2),
                border    = new RectOffset(5, 5, 5, 5),
            };

            changelogStyle = new GUIStyle(EditorStyles.textArea)
            {
                fontSize = 11,
                normal   = { textColor = colTextPrimary, background = texChangelogBg },
                focused  = { textColor = colTextPrimary, background = texChangelogBg },
                padding  = new RectOffset(6, 6, 4, 4),
                wordWrap = true,
            };

            buildTypeBtnOff = new GUIStyle
            {
                fontSize  = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal    = { textColor = colTextMuted,   background = texTypeOff },
                hover     = { textColor = colTextPrimary, background = MakeRoundedTex(32, 32, new Color(0.24f, 0.24f, 0.32f, 1f), 6) },
                padding   = new RectOffset(6, 6, 4, 4),
                margin    = new RectOffset(2, 2, 0, 0),
                border    = new RectOffset(6, 6, 6, 6),
            };

            buildTypeBtnOn = new GUIStyle(buildTypeBtnOff)
            {
                normal = { textColor = colAccent, background = texTypeOn },
            };
        }

        // ─── GUI ──────────────────────────────────────────────────────────────────

        void OnGUI()
        {
            BuildStyles();
            EditorGUI.DrawRect(new Rect(0, 0, position.width, position.height), colBg);

            string gameId    = "";
            bool   hasGameId = false;
            try
            {
                using (var sr = new StreamReader(Application.streamingAssetsPath + "/GameID.txt"))
                {
                    gameId    = sr.ReadToEnd();
                    hasGameId = !string.IsNullOrEmpty(gameId);
                }
            }
            catch { }

            bool has7Zip      = !string.IsNullOrEmpty(EditorPrefs.GetString("VBO_7ZipPath"));
            string outputDirectory = DefaultBuildDirectory;
            bool hasBuildPath = !string.IsNullOrEmpty(outputDirectory);
            bool hasServer    = !string.IsNullOrEmpty(EditorPrefs.GetString("VBO_BuildServerPath"));
            // Source de content sur le NAS : testé en tâche de fond (OnGUI tourne 10 fois/s, un partage lent figeait l'éditeur)
            bool hasContent   =  NetworkPathProbe.DirectoryExists(EditorPrefs.GetString("VBO_ContentSourcePath") + "/" + Application.productName);
            bool canBuild     = hasGameId && hasBuildPath;

            EditorGUILayout.Space(12);

            // ── Titre ──
            var activeTarget = EditorUserBuildSettings.activeBuildTarget;
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            DrawBuildLogo(activeTarget);
            GUILayout.Space(10);
            GUILayout.Label("VARONIA BUILD", headerStyle, GUILayout.Height(BuildLogoSize));
            GUILayout.FlexibleSpace();

            EditorGUILayout.BeginVertical(GUILayout.Height(BuildLogoSize), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginHorizontal(GUILayout.ExpandWidth(false));

            // Icone + nom de la plateforme cible active (Build Settings d'Unity)
            string targetLabel;
            string iconName;
            switch (activeTarget)
            {
                case BuildTarget.Android:
                    targetLabel = "ANDROID";
                    iconName    = "BuildSettings.Android";
                    break;
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                    targetLabel = "WINDOWS";
                    iconName    = "BuildSettings.Standalone";
                    break;
                case BuildTarget.iOS:
                    targetLabel = "iOS";
                    iconName    = "BuildSettings.iPhone";
                    break;
                case BuildTarget.WebGL:
                    targetLabel = "WEBGL";
                    iconName    = "BuildSettings.WebGL";
                    break;
                default:
                    targetLabel = activeTarget.ToString().ToUpper();
                    iconName    = "BuildSettings.SelectedIcon";
                    break;
            }
            var targetIcon = EditorGUIUtility.IconContent(iconName);
            targetIcon.tooltip = "Active build target (Unity Build Settings): " + activeTarget;
            GUILayout.Label(targetIcon, GUIStyle.none, GUILayout.Width(20), GUILayout.Height(20));
            GUILayout.Space(4);
            GUILayout.Label(targetLabel, tagStyle);
            GUILayout.Space(12);

            Color  pillCol  = canBuild ? colAccent : colError;
            string pillText = canBuild ? "  READY  " : "  ERROR  ";
            var    pill     = new GUIStyle(tagStyle);
            pill.normal.textColor  = pillCol;
            if (_cachedPillTex == null || _cachedPillCol != pillCol)
            {
                _cachedPillCol = pillCol;
                _cachedPillTex = MakeRoundedTex(32, 32, new Color(pillCol.r, pillCol.g, pillCol.b, 0.15f), 6);
            }
            pill.normal.background = _cachedPillTex;
            GUILayout.Label(pillText, pill);

            EditorGUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndVertical();
            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();

            settingsScroll = EditorGUILayout.BeginScrollView(settingsScroll);

            // ── Récap éditable : nom du jeu · compagnie (PlayerSettings) ──
            var recapLblStyle = new GUIStyle
            {
                fontSize  = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleRight,
                normal    = { textColor = colTextMuted },
                padding   = new RectOffset(0, 6, 4, 4),
            };

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);

            GUILayout.Label("GAME", recapLblStyle, GUILayout.Width(44));
            EditorGUI.BeginChangeCheck();
            string newProduct = EditorGUILayout.TextField(PlayerSettings.productName);
            if (EditorGUI.EndChangeCheck()) PlayerSettings.productName = newProduct;

            GUILayout.Space(8);

            GUILayout.Label("COMPANY", recapLblStyle, GUILayout.Width(64));
            EditorGUI.BeginChangeCheck();
            string newCompany = EditorGUILayout.TextField(PlayerSettings.companyName);
            if (EditorGUI.EndChangeCheck()) PlayerSettings.companyName = newCompany;

            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(12);

            bool twoColumns = position.width >= TwoColumnWidth;
            EditorGUILayout.BeginHorizontal(GUILayout.ExpandHeight(false));
            GUILayout.Space(12);
            // Laisser la place au défilement vertical quand les options ou l'historique sont ouverts.
            GUILayoutOption leftWidth = twoColumns ? GUILayout.Width(Mathf.Floor((position.width - 40f) * 0.48f)) : GUILayout.ExpandWidth(true);
            EditorGUILayout.BeginVertical(leftWidth, GUILayout.ExpandHeight(false));

            DrawBuildSettings(activeTarget, outputDirectory);
            GUILayout.Space(8);
            // ── Card Statut ──
            Color statusAccent = !canBuild ? colError : (!hasContent || !hasServer) ? colWarn : colAccent;
            DrawCard(() =>
            {
                DrawSectionLabel("STATUS  ·  GAME ID " + (hasGameId ? gameId : "—"));
                EditorGUILayout.Space(4);
                DrawDivider();
                EditorGUILayout.Space(6);
                DrawStatusRow("Game ID",     hasGameId,    gameId, "Not set",  isError: true);
                DrawStatusRow("Build Path",  hasBuildPath, outputDirectory, "Not set", isError: true);
                DrawStatusRow("7-Zip",       has7Zip,      "OK",   "Not set",  isError: true);
                DrawStatusRow("Server Path", hasServer,    "OK",   "Not set",  isError: false);
                DrawStatusRow("Content",     hasContent,   "Found","Missing",  isError: false);

                // ── Import de la loca locale vers la source de content ──
                string langSrc     = Application.persistentDataPath + "/Language";
                string contentRoot = EditorPrefs.GetString("VBO_ContentSourcePath");
                string langDst     = contentRoot + "/" + Application.productName + "/Language";
                bool   hasLangSrc  = Directory.Exists(langSrc);
                bool   hasDstRoot  = !string.IsNullOrEmpty(contentRoot);

                EditorGUILayout.Space(6);
                DrawDivider();
                EditorGUILayout.Space(6);

                DrawStatusRow("Language (local)", hasLangSrc,
                    hasLangSrc ? string.Join(", ", LanguageFolders(langSrc)) : "",
                    "No Language folder", isError: false);

                EditorGUILayout.Space(4);
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();

                var importBtnStyle = new GUIStyle(buttonStyle)
                {
                    fontSize = 9,
                    padding  = new RectOffset(10, 10, 4, 4),
                };

                using (new EditorGUI.DisabledScope(!hasLangSrc || !hasDstRoot))
                    if (GUILayout.Button(new GUIContent("📥  Import Language into Content",
                            hasDstRoot
                                ? "Copy this machine's Language folder into the content source for Content.zip."
                                : "Set the Content Source Path in Settings first."),
                            importBtnStyle, GUILayout.Height(22), GUILayout.Width(210)))
                        ImportLanguageToContent(langSrc, langDst);

                EditorGUILayout.EndHorizontal();
            }, statusAccent);

            if (twoColumns)
            {
                EditorGUILayout.EndVertical();
                GUILayout.Space(12);
                EditorGUILayout.BeginVertical(GUILayout.MinWidth(0), GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(false));
            }
            else GUILayout.Space(8);

            float changelogHeight = twoColumns ? Mathf.Clamp(position.height - 294f, 220f, 420f) : 220f;
            DrawReleaseNotes(gameId, changelogHeight);

            EditorGUILayout.EndVertical();
            GUILayout.Space(12);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(6);
            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(12);
            if (twoColumns)
            {
                DrawFolderButtons(gameId, outputDirectory, GUILayout.Width(124));
                GUILayout.FlexibleSpace();
            }
            DrawBuildButton(gameId, canBuild, twoColumns ? GUILayout.Width(232) : GUILayout.ExpandWidth(true));
            GUILayout.Space(12);
            EditorGUILayout.EndHorizontal();

            if (!twoColumns)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(12);
                DrawFolderButtons(gameId, outputDirectory, GUILayout.ExpandWidth(true));
                GUILayout.Space(12);
                EditorGUILayout.EndHorizontal();
            }

            // ── Android : Build & Install / Install (dernier APK) ──
            if (activeTarget == BuildTarget.Android)
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(12);

                var andStyle = new GUIStyle(buttonStyle);
                andStyle.normal.background = MakeRoundedTex(32, 32, new Color(0.45f, 0.75f, 0.40f, 0.18f), 5);
                andStyle.normal.textColor  = new Color(0.60f, 0.90f, 0.45f, 1f);
                andStyle.hover.textColor   = Color.white;

                using (new EditorGUI.DisabledScope(!canBuild || PipelineBusy))
                {
                    if (GUILayout.Button(new GUIContent("📲  BUILD & INSTALL",
                            "Build the APK and install it on the ADB device. The Zip and Copy to Server steps are skipped."),
                            andStyle, GUILayout.Height(30)))
                    {
                        StartPipeline(gameId, install: true);
                    }
                }

                GUILayout.Space(4);

                bool apkExists = NetworkPathProbe.FileExists(ApkPath()); // dossier de build, parfois sur le réseau
                using (new EditorGUI.DisabledScope(!apkExists || PipelineBusy))
                {
                    if (GUILayout.Button(new GUIContent(apkExists ? "📲  INSTALL (LATEST APK)" : "📲  INSTALL (NO APK)",
                            "Install the latest APK on the ADB device."),
                            andStyle, GUILayout.Height(30)))
                        InstallLastApk();
                }

                GUILayout.Space(12);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.Space(8);
        }

        void DrawBuildLogo(BuildTarget activeTarget)
        {
            // Varonia packages desktop runs as Windows. For Android this field edits
            // the default project icon and leaves platform-specific icon layers intact.
            bool defaultIcon = activeTarget == BuildTarget.Android;
            var group = defaultIcon ? BuildTargetGroup.Unknown : BuildTargetGroup.Standalone;
            Texture2D assigned = GetBuildIcons(group).FirstOrDefault(icon => icon != null);
            Texture2D preview = assigned;
            if (preview == null && !defaultIcon)
                preview = GetBuildIcons(BuildTargetGroup.Unknown).FirstOrDefault(icon => icon != null);

            string tooltip = defaultIcon
                ? "Change the default project icon in Player Settings."
                : "Change the Windows icon at all sizes. Clear this field to restore the default project icon.";
            Rect rect = EditorGUILayout.GetControlRect(false, BuildLogoSize, GUILayout.Width(BuildLogoSize));
            using (new EditorGUI.DisabledScope(PipelineBusy))
            {
                EditorGUI.BeginChangeCheck();
                var selected = (Texture2D)EditorGUI.ObjectField(rect, new GUIContent("", tooltip), preview,
                    typeof(Texture2D), allowSceneObjects: false);
                if (EditorGUI.EndChangeCheck() && selected != assigned)
                    SetBuildLogo(group, selected);
            }
        }

        static Texture2D[] GetBuildIcons(BuildTargetGroup group)
        {
#if UNITY_2021_2_OR_NEWER
            return PlayerSettings.GetIcons(NamedBuildTarget.FromBuildTargetGroup(group), IconKind.Application);
#else
            return PlayerSettings.GetIconsForTargetGroup(group, IconKind.Application);
#endif
        }

        static void SetBuildLogo(BuildTargetGroup group, Texture2D icon)
        {
#if UNITY_2021_2_OR_NEWER
            var target = NamedBuildTarget.FromBuildTargetGroup(group);
            int count = PlayerSettings.GetIconSizes(target, IconKind.Application).Length;
#else
            int count = PlayerSettings.GetIconSizesForTargetGroup(group, IconKind.Application).Length;
#endif
            Texture2D[] icons = icon == null ? Array.Empty<Texture2D>() : Enumerable.Repeat(icon, count).ToArray();
#if UNITY_2021_2_OR_NEWER
            PlayerSettings.SetIcons(target, icons, IconKind.Application);
#else
            PlayerSettings.SetIconsForTargetGroup(group, icons, IconKind.Application);
#endif
        }

        void DrawBuildSettings(BuildTarget activeTarget, string outputDirectory)
        {
            DrawCard(() =>
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label("BUILD TYPE", sectionStyle, GUILayout.Width(80), GUILayout.Height(28));
                if (GUILayout.Button("NORMAL", Normal ? buildTypeBtnOn : buildTypeBtnOff, GUILayout.Height(28), GUILayout.ExpandWidth(true)))
                { Normal = true; BetaVersion = false; LTS = false; }
                if (GUILayout.Button("BETA", BetaVersion ? buildTypeBtnOn : buildTypeBtnOff, GUILayout.Height(28), GUILayout.ExpandWidth(true)))
                { BetaVersion = true; Normal = false; LTS = false; }
                if (GUILayout.Button("LTS", LTS ? buildTypeBtnOn : buildTypeBtnOff, GUILayout.Height(28), GUILayout.ExpandWidth(true)))
                { LTS = true; Normal = false; BetaVersion = false; }
                EditorGUILayout.EndHorizontal();
            }, colAccent);

            GUILayout.Space(8);
            // ── Card Options (toggles indépendants) ──
            DrawCard(() =>
            {
                DrawSectionLabel("OPTIONS");
                EditorGUILayout.Space(4);
                DrawDivider();
                EditorGUILayout.Space(6);
                BuildEnabled = DrawSwitch(buildOption, BuildEnabled);
                ZipBuild = DrawSwitch(zipOption, ZipBuild);
                CopyToServer = DrawSwitch(copyOption, CopyToServer);
                EditorGUILayout.Space(4);
                showAdvancedOptions = EditorGUILayout.Foldout(showAdvancedOptions, "Advanced Options", true);
                if (showAdvancedOptions) DrawAdvancedOptions(activeTarget, outputDirectory);
            }, colTextMuted);

            DrawDlcCard();
        }

        void DrawReleaseNotes(string gameId, float changelogHeight)
        {
            // ── Card ChangeLog (catégories) ──
            DrawCard(() =>
            {
                DrawSectionLabel("CHANGELOG");
                EditorGUILayout.Space(4);
                DrawDivider();
                EditorGUILayout.Space(6);

                _scrollLog = EditorGUILayout.BeginScrollView(_scrollLog, GUILayout.Height(changelogHeight));

                DrawChangelogCategory("✦  ADDED", ref ChangelogAdded, new Color(0.30f, 0.85f, 0.65f, 1f));
                EditorGUILayout.Space(4);
                DrawChangelogCategory("✧  CHANGED", ref ChangelogChanged, new Color(0.55f, 0.75f, 1f, 1f));
                EditorGUILayout.Space(4);
                DrawChangelogCategory("✔  FIXED", ref ChangelogFixed, new Color(1f, 0.75f, 0.30f, 1f));
                EditorGUILayout.Space(4);
                DrawChangelogCategory("✖  REMOVED", ref ChangelogRemoved, new Color(1f, 0.40f, 0.40f, 1f));
                EditorGUILayout.Space(4);
                DrawChangelogCategory("📝  NOTES", ref ChangelogNotes, colTextMuted);

                EditorGUILayout.EndScrollView();

                EditorGUILayout.Space(4);
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();

                var clearBtnStyle = new GUIStyle(buttonStyle);
                clearBtnStyle.fontSize = 9;
                clearBtnStyle.padding  = new RectOffset(10, 10, 4, 4);

                // Copie le changelog EXACTEMENT tel qu'il sera écrit dans Changelog.txt au build
                // (même en-tête, mêmes catégories, mêmes puces) — utile pour le coller ailleurs
                // sans avoir à lancer un build.
                bool hasChangelog = !string.IsNullOrEmpty(ChangelogAdded)   || !string.IsNullOrEmpty(ChangelogChanged)
                                 || !string.IsNullOrEmpty(ChangelogFixed)   || !string.IsNullOrEmpty(ChangelogRemoved)
                                 || !string.IsNullOrEmpty(ChangelogNotes);

                using (new EditorGUI.DisabledScope(!hasChangelog))
                    if (GUILayout.Button("Copy Changelog", clearBtnStyle, GUILayout.Height(24)))
                    {
                        EditorGUIUtility.systemCopyBuffer =
                            BuildChangelogText(!string.IsNullOrEmpty(gameId) ? gameId.Trim() : "—");
                        ShowNotification(new GUIContent("Changelog copied"));
                    }

                GUILayout.Space(4);

                if (GUILayout.Button("Clear Fields", clearBtnStyle, GUILayout.Height(24)))
                {
                    ChangelogAdded = ChangelogChanged = ChangelogFixed = ChangelogRemoved = ChangelogNotes = "";
                }
                EditorGUILayout.EndHorizontal();
            }, colTextMuted);

            EditorGUILayout.Space(8);

            // ── Card Historique ──
            DrawCard(() =>
            {
                EditorGUILayout.BeginHorizontal();
                DrawSectionLabel("HISTORY");
                GUILayout.FlexibleSpace();

                var toggleHistStyle = new GUIStyle
                {
                    fontSize  = 9,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                    normal    = { textColor = colAccent },
                    padding   = new RectOffset(8, 8, 4, 4),
                };
                string histLabel = _showHistory
                    ? $"▼  Hide ({ChangelogHistory.Count})"
                    : $"▶  Show ({ChangelogHistory.Count})";
                if (GUILayout.Button(histLabel, toggleHistStyle, GUILayout.Height(20)))
                    _showHistory = !_showHistory;

                EditorGUILayout.EndHorizontal();

                if (_showHistory && ChangelogHistory.Count > 0)
                {
                    EditorGUILayout.Space(4);
                    DrawDivider();
                    EditorGUILayout.Space(4);

                    _scrollHistory = EditorGUILayout.BeginScrollView(_scrollHistory, GUILayout.Height(180));

                    for (int i = ChangelogHistory.Count - 1; i >= 0; i--)
                    {
                        var entry = ChangelogHistory[i];
                        var entryHeaderStyle = new GUIStyle
                        {
                            fontSize  = 10,
                            fontStyle = FontStyle.Bold,
                            normal    = { textColor = colAccent },
                            padding   = new RectOffset(0, 0, 2, 2),
                        };
                        GUILayout.Label($"v{entry.Version}  ·  {entry.Date}  ·  {entry.Type}", entryHeaderStyle);

                        var entryBodyStyle = new GUIStyle
                        {
                            fontSize = 9,
                            normal   = { textColor = colTextSecond },
                            padding  = new RectOffset(8, 0, 0, 4),
                            wordWrap = true,
                        };

                        if (!string.IsNullOrEmpty(entry.Added))   GUILayout.Label($"Added: {entry.Added.Replace("\n", ", ")}",   entryBodyStyle);
                        if (!string.IsNullOrEmpty(entry.Changed)) GUILayout.Label($"Changed: {entry.Changed.Replace("\n", ", ")}", entryBodyStyle);
                        if (!string.IsNullOrEmpty(entry.Fixed))   GUILayout.Label($"Fixed: {entry.Fixed.Replace("\n", ", ")}",   entryBodyStyle);
                        if (!string.IsNullOrEmpty(entry.Removed)) GUILayout.Label($"Removed: {entry.Removed.Replace("\n", ", ")}", entryBodyStyle);

                        EditorGUILayout.Space(4);

                        if (i > 0)
                        {
                            Rect sep = GUILayoutUtility.GetRect(1, 1);
                            sep.x += 8; sep.width -= 16;
                            EditorGUI.DrawRect(sep, colDivider);
                            EditorGUILayout.Space(4);
                        }
                    }

                    EditorGUILayout.EndScrollView();
                }
                else if (_showHistory && ChangelogHistory.Count == 0)
                {
                    EditorGUILayout.Space(4);
                    DrawDivider();
                    EditorGUILayout.Space(8);
                    var emptyStyle = new GUIStyle
                    {
                        fontSize  = 10,
                        alignment = TextAnchor.MiddleCenter,
                        normal    = { textColor = colTextMuted },
                    };
                    GUILayout.Label("No changelog history", emptyStyle);
                    EditorGUILayout.Space(8);
                }
            }, colTextMuted);
        }

        void DrawBuildButton(string gameId, bool canBuild, GUILayoutOption width)
        {
            string buildLabel;
            Color  buildCol;

            if (PipelineBusy)
            {
                buildLabel = "IN PROGRESS…";
                buildCol = colBtnNormal;
            }
            else if (BuildEnabled)
            {
                buildLabel = "🛠️  BUILD";
                buildCol   = colAccent;
            }
            else if (ZipBuild)
            {
                buildLabel = CopyToServer ? "ZIP + COPY TO SERVER" : "ZIP";
                buildCol   = colWarn;
            }
            else if (CopyToServer)
            {
                buildLabel = "COPY TO SERVER";
                buildCol   = colWarn;
            }
            else
            {
                buildLabel = "Select a step";
                buildCol   = colError;
            }

            if (_cachedBuildNormalTex == null || _cachedBuildCol != buildCol)
            {
                _cachedBuildCol = buildCol;
                _cachedBuildNormalTex = MakeRoundedTex(32, 32, new Color(buildCol.r, buildCol.g, buildCol.b, 0.80f), 8);
                _cachedBuildHoverTex = MakeRoundedTex(32, 32, buildCol, 8);
                _cachedBuildActiveTex = MakeRoundedTex(32, 32, new Color(buildCol.r * 0.75f, buildCol.g * 0.75f, buildCol.b * 0.75f, 1f), 8);
            }

            var buildBtnStyle = new GUIStyle
            {
                fontSize  = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal    = { textColor = Color.white, background = _cachedBuildNormalTex },
                hover     = { textColor = Color.white, background = _cachedBuildHoverTex },
                active    = { textColor = Color.white, background = _cachedBuildActiveTex },
                border    = new RectOffset(8, 8, 8, 8),
            };

            using (new EditorGUI.DisabledScope(!canBuild || PipelineBusy || (!BuildEnabled && !ZipBuild && !CopyToServer)))
            {
                if (GUILayout.Button(buildLabel, buildBtnStyle, width, GUILayout.Height(38)))
                    StartPipeline(gameId);
            }
        }

        void DrawFolderButtons(string gameId, string outputDirectory, GUILayoutOption width)
        {
            var folderStyle = new GUIStyle(buttonStyle);
            if (_cachedFolderTex == null)
                _cachedFolderTex = MakeRoundedTex(32, 32, new Color(colAccent.r, colAccent.g, colAccent.b, 0.13f), 5);
            folderStyle.normal.background = _cachedFolderTex;
            folderStyle.normal.textColor  = colAccent;
            folderStyle.hover.textColor   = Color.white;

            string serverRoot = EditorPrefs.GetString("VBO_BuildServerPath");
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(serverRoot) || string.IsNullOrWhiteSpace(gameId)))
                if (GUILayout.Button("📁  Server Path", folderStyle, width, GUILayout.Height(30)))
                    OpenFolder(serverRoot, gameId.Trim());

            GUILayout.Space(4);

            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(outputDirectory)))
                if (GUILayout.Button("📁  Build Path", folderStyle, width, GUILayout.Height(30)))
                    OpenFolder(outputDirectory);
        }

        static async void OpenFolder(string path, string subfolder = null)
        {
            try
            {
                string directory = Path.GetFullPath(subfolder == null ? path : Path.Combine(path, subfolder));
                if (await Task.Run(() => Directory.Exists(directory)))
                    EditorUtility.OpenWithDefaultApp(directory);
                else
                    UnityEngine.Debug.LogWarning($"[VaroniaBuild] Folder missing or inaccessible: {directory}");
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[VaroniaBuild] Could not open the folder: {e.Message}");
            }
        }

        // ─── Row helpers ──────────────────────────────────────────────────────────

        void DrawStatusRow(string label, bool ok, string okText, string errText, bool isError)
        {
            Color col = ok ? colAccent : (isError ? colError : colWarn);
            EditorGUILayout.BeginHorizontal();

            var dotStyle = new GUIStyle { fontSize = 11, fontStyle = FontStyle.Bold, normal = { textColor = col }, padding = new RectOffset(0, 4, 2, 2) };
            GUILayout.Label("●", dotStyle, GUILayout.Width(16));

            var lblStyle = new GUIStyle { fontSize = 11, normal = { textColor = colTextSecond }, padding = new RectOffset(0, 0, 2, 2) };
            GUILayout.Label(label, lblStyle, GUILayout.Width(100));

            var valStyle = new GUIStyle { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, normal = { textColor = col }, padding = new RectOffset(0, 0, 2, 2) };
            string value = ok ? okText : errText;
            valStyle.clipping = TextClipping.Clip;
            GUILayout.Label(new GUIContent(value, value), valStyle, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));
            EditorGUILayout.EndHorizontal();
        }

        void DrawAdvancedOptions(BuildTarget target, string directory)
        {
            EditorGUILayout.LabelField(new GUIContent("Default Build Folder", "The game and its archive are written directly to this folder."));
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.SelectableLabel(directory, EditorStyles.textField, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true), GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (GUILayout.Button("Browse…", GUILayout.ExpandWidth(false)))
            {
                string selected = EditorUtility.OpenFolderPanel("Choose the local build folder", directory, "");
                if (!string.IsNullOrEmpty(selected))
                    EditorUserSettings.SetConfigValue(BuildDirectoryKey, Path.GetFullPath(selected));
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(EditorUserSettings.GetConfigValue(BuildDirectoryKey))))
                if (GUILayout.Button(new GUIContent("Reset", "Use the game's folder under the Varonia root."), GUILayout.ExpandWidth(false)))
                    EditorUserSettings.SetConfigValue(BuildDirectoryKey, "");
            EditorGUILayout.EndHorizontal();

            var localBuildNote = new GUIStyle(EditorStyles.wordWrappedLabel)
            {
                fontStyle = FontStyle.Italic,
                normal = { textColor = new Color(1f, 0.62f, 0.30f) }
            };
            EditorGUILayout.LabelField("This folder is for local build output only. Server copies use the configured server path.", localBuildNote);

            DontOverwriteSameDay = DrawSwitch(keepBuildsOption, DontOverwriteSameDay);
            if (!SupportsWindowsShortcut(target)) return;
            createWindowsShortcut = DrawSwitch(shortcutOption, createWindowsShortcut);
            if (createWindowsShortcut) DrawWindowsShortcuts();
        }

        void DrawWindowsShortcuts()
        {
            int removeAt = -1;
            for (int i = 0; i < windowsShortcuts.Count; i++)
            {
                var shortcut = windowsShortcuts[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Name", "Shortcut file name (.lnk)"), GUILayout.Width(68));
                shortcut.Name = EditorGUILayout.TextField(shortcut.Name, GUILayout.MinWidth(0));
                if (GUILayout.Button("Remove", GUILayout.ExpandWidth(false))) removeAt = i;
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Arguments", "Example: -fps -screen-fullscreen 0"), GUILayout.Width(68));
                shortcut.Arguments = EditorGUILayout.TextField(shortcut.Arguments, GUILayout.MinWidth(0));
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
                windowsShortcuts[i] = shortcut;
            }

            if (removeAt >= 0)
            {
                GUI.FocusControl(null);
                windowsShortcuts.RemoveAt(removeAt);
            }
            if (GUILayout.Button("Add Shortcut", GUILayout.ExpandWidth(false)))
            {
                int number = windowsShortcuts.Count + 1;
                string name;
                do { name = "Shortcut " + number++; }
                while (windowsShortcuts.Any(s => string.Equals(s.FileName, name + ".lnk", StringComparison.OrdinalIgnoreCase)));
                windowsShortcuts.Add(new WindowsBuildShortcut(name));
            }

            string error = VaroniaBuildShortcut.GetValidationError(windowsShortcuts);
            if (error != null) EditorGUILayout.HelpBox(error, MessageType.Error);
        }

        static bool SupportsWindowsShortcut(BuildTarget target) =>
            Application.platform == RuntimePlatform.WindowsEditor &&
            (target == BuildTarget.StandaloneWindows64 || target == BuildTarget.StandaloneWindows);

        static bool DrawSwitch(GUIContent option, bool value)
        {
            Rect row = EditorGUILayout.GetControlRect(false, 24f, GUIStyle.none, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));
            GUI.SetNextControlName(option.text);
            bool enabled = EditorGUI.Toggle(row, value, GUIStyle.none);
            GUI.Label(row, option, switchLabelStyle);
            EditorGUIUtility.AddCursorRect(row, MouseCursor.Link);

            if (Event.current.type == EventType.Repaint)
            {
                var track = new Rect(row.xMax - 38f, Mathf.Round(row.center.y - 10f), 36f, 20f);
                if (GUI.GetNameOfFocusedControl() == option.text)
                {
                    var outline = new Rect(track.x - 2f, track.y - 2f, track.width + 4f, track.height + 4f);
                    GUI.DrawTexture(outline, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colTextPrimary, 0f, 12f);
                }
                GUI.DrawTexture(track, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, enabled ? colAccent : colTextMuted, 0f, 10f);
                var thumb = new Rect(enabled ? track.xMax - 18f : track.x + 2f, track.y + 2f, 16f, 16f);
                GUI.DrawTexture(thumb, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Color.white, 0f, 8f);
            }
            return enabled;
        }

        // ─── Draw helpers ─────────────────────────────────────────────────────────

        void DrawCard(Action content, Color accentColor)
        {
            Rect r = EditorGUILayout.BeginVertical(cardStyle, GUILayout.ExpandHeight(false));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, colCard);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2), accentColor);
            }
            content();
            EditorGUILayout.EndVertical();
        }

        void DrawSectionLabel(string text) => GUILayout.Label(text, sectionStyle);

        // ═════════════════════════════════════════════════════════════════════
        //  Import Language → source de content
        // ═════════════════════════════════════════════════════════════════════

        /// <summary>Noms des sous-dossiers de langue présents (Fr, En, Es…).</summary>
        static string[] LanguageFolders(string root)
        {
            try
            {
                var dirs = Directory.GetDirectories(root);
                var names = new string[dirs.Length];
                for (int i = 0; i < dirs.Length; i++) names[i] = Path.GetFileName(dirs[i]);
                return names;
            }
            catch { return new string[0]; }
        }

        /// <summary>
        /// Copie le dossier Language de CETTE machine (persistentDataPath, celui qu'édite le
        /// Language Editor) dans la source de content, qui est compressée en Content.zip puis
        /// poussée sur tous les postes. Opération destructive à destination → confirmation requise.
        /// </summary>
        void ImportLanguageToContent(string src, string dst)
        {
            bool dstExists = Directory.Exists(dst);
            var  srcLangs  = LanguageFolders(src);
            var  dstLangs  = dstExists ? LanguageFolders(dst) : new string[0];

            // Langues présentes à destination mais absentes en local : elles seraient PERDUES.
            var lost = new List<string>();
            foreach (var d in dstLangs)
            {
                bool found = false;
                foreach (var s in srcLangs)
                    if (string.Equals(s, d, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                if (!found) lost.Add(d);
            }

            string msg =
                "This machine's Language folder will be copied into the content source.\n\n" +
                $"Source        : {src}\n" +
                $"Destination : {dst}\n\n" +
                $"Local languages: {(srcLangs.Length > 0 ? string.Join(", ", srcLangs) : "(none)")}\n\n";

            if (dstExists)
            {
                msg += "⚠  The existing Language folder at the destination will be replaced in full.\n";
                if (lost.Count > 0)
                    msg += $"⚠  These languages will be removed from the destination: {string.Join(", ", lost)}\n";
                msg += "\n";
            }

            msg += "This content is distributed to all stations in Content.zip.\n" +
                   "Make sure the local translations are the version you want to distribute.";

            if (!EditorUtility.DisplayDialog("Import Language into Content", msg,
                                             dstExists ? "Import and Replace" : "Import", "Cancel"))
                return;

            try
            {
                EditorUtility.DisplayProgressBar("Import Language", "Removing the previous version…", 0.15f);
                if (dstExists) DeleteDirectoryAndWait(dst);

                EditorUtility.DisplayProgressBar("Import Language", "Copying…", 0.4f);
                CopyDirectory(src, dst);

                EditorUtility.ClearProgressBar();
                ShowNotification(new GUIContent("Language folder imported"));
                UnityEngine.Debug.Log($"[VaroniaBuild] Language folder imported : {src}  →  {dst}");
            }
            catch (Exception e)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog("Import failed",
                    "Copy failed:\n\n" + e.Message +
                    "\n\nThe destination may contain a partial copy. Check it before building.", "OK");
                UnityEngine.Debug.LogError("[VaroniaBuild] Language import failed: " + e);
            }
        }

        // La destination est très souvent un partage réseau (\\serveur\ContentSource...). Sur SMB :
        //   • Directory.Delete(recursive) rend la main AVANT que le serveur ait fini de supprimer ;
        //   • le cache de répertoires peut faire échouer la création d'un sous-dossier juste après
        //     celle de son parent (DirectoryNotFoundException sur un chemin pourtant valide).
        // D'où l'attente de suppression effective et les retries ci-dessous.

        const int NetRetries  = 5;
        const int NetDelayMs  = 400;

        /// <summary>Supprime un dossier et NE REND LA MAIN QUE lorsqu'il a réellement disparu.</summary>
        static void DeleteDirectoryAndWait(string path)
        {
            if (!Directory.Exists(path)) return;

            for (int attempt = 0; attempt <= NetRetries; attempt++)
            {
                try { Directory.Delete(path, true); }
                catch (IOException)                 when (attempt < NetRetries) { }
                catch (UnauthorizedAccessException) when (attempt < NetRetries) { }

                // Le partage peut mettre un instant à refléter la suppression.
                for (int w = 0; w < 20 && Directory.Exists(path); w++)
                    System.Threading.Thread.Sleep(NetDelayMs / 4);

                if (!Directory.Exists(path)) return;
            }

            throw new IOException(
                $"Could not delete '{path}'.\nA file may be open " +
                "or the network share may be unavailable.");
        }

        /// <summary>CreateDirectory tolérant aux latences réseau.</summary>
        static void EnsureDirectory(string path)
        {
            for (int attempt = 0; attempt < NetRetries; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(path);
                    if (Directory.Exists(path)) return;
                }
                // DirectoryNotFoundException dérive d'IOException : ce catch la couvre aussi.
                catch (IOException) { }

                System.Threading.Thread.Sleep(NetDelayMs);
            }

            // Dernière tentative sans filet : laisse remonter l'exception réelle si ça échoue encore.
            Directory.CreateDirectory(path);
        }

        static void CopyFileWithRetry(string src, string dst)
        {
            for (int attempt = 0; attempt < NetRetries; attempt++)
            {
                try { File.Copy(src, dst, true); return; }
                // Le plus dérivé d'abord : DirectoryNotFoundException hérite d'IOException.
                // Cas typique du réseau : le dossier parent n'est pas encore visible → on le recrée.
                catch (DirectoryNotFoundException) { EnsureDirectory(Path.GetDirectoryName(dst)); }
                catch (IOException)                { }

                System.Threading.Thread.Sleep(NetDelayMs);
            }
            File.Copy(src, dst, true);
        }

        static void CopyDirectory(string src, string dst)
        {
            EnsureDirectory(dst);

            foreach (var file in Directory.GetFiles(src))
                CopyFileWithRetry(file, Path.Combine(dst, Path.GetFileName(file)));

            foreach (var dir in Directory.GetDirectories(src))
                CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
        }

        void DrawDivider()
        {
            Rect r = GUILayoutUtility.GetRect(1, 1);
            EditorGUI.DrawRect(r, colDivider);
        }

        // ─── Logique ─────────────────────────────────────────────────────────────

        void savelog()
        {
            // Archive le changelog actuel dans l'historique avant de builder
            var currentEntry = new ChangelogEntry
            {
                Date    = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Version = DateTime.Now.ToString("yyyy.M.d"),
                Type    = BetaVersion ? "BETA" : LTS ? "LTS" : "RELEASE",
                Added   = ChangelogAdded,
                Changed = ChangelogChanged,
                Fixed   = ChangelogFixed,
                Removed = ChangelogRemoved,
                Notes   = ChangelogNotes,
            };

            if (!currentEntry.IsEmpty)
            {
                ChangelogHistory.Add(currentEntry);
                // Garde les 50 derniers max
                if (ChangelogHistory.Count > 50)
                    ChangelogHistory.RemoveAt(0);
            }

            // Sauvegarde dans les EditorPrefs (sera persisté par OnDisable)
            EditorPrefs.SetString(Application.productName + "Build", JsonUtility.ToJson(this, false));
        }

        // ── Helper pour dessiner une catégorie de changelog ──────────────────

        void DrawChangelogCategory(string label, ref string content, Color labelColor)
        {
            var catLabelStyle = new GUIStyle
            {
                fontSize  = 10,
                fontStyle = FontStyle.Bold,
                normal    = { textColor = labelColor },
                padding   = new RectOffset(0, 0, 2, 2),
            };
            GUILayout.Label(label, catLabelStyle);

            content = EditorGUILayout.TextArea(content, changelogStyle, GUILayout.MinHeight(32));
        }

        // ── Pipeline ─────────────────────────────────────────────────────────────

        static bool PipelineBusy => pipelineRunning || BuildPipeline.isBuildingPlayer;

        sealed class BuildJob
        {
            public string GameId, Directory, ProductName, PlayerPath, SevenZipPath, ContentRoot, ContentDirectory, ServerRoot;
            public string Changelog, Version, LaunchSerial;
            public bool Build, Zip, VerifyZip, Copy, Install, KeepSameDayBuilds, Beta, Lts, HasContent;
            public WindowsBuildShortcut[] Shortcuts;
            public BuildTarget Target;
            public string[] Scenes;
            public VaroniaDlcState[] Dlcs;
            public bool ProjectHasDlcs;

            public string ServerVersion => Version + (Beta ? "_BETA" : Lts ? "_LTS" : "");
            public string GameArchive => Path.Combine(Directory, VaroniaBuildArtifacts.GameArchive);
            public string ContentArchive => Path.Combine(Directory, VaroniaBuildArtifacts.ContentArchive);
        }

        void StartPipeline(string gameId, bool install = false)
        {
            BeginPipeline(this, gameId, install, null);
        }

        static async void BeginPipeline(VaroniaBuild window, string gameId, bool install, string serial)
        {
            if (PipelineBusy)
            {
                UnityEngine.Debug.LogWarning("[VaroniaBuild] A Varonia operation is already in progress.");
                return;
            }

            pipelineRunning = true;
            string step = "Preparation";
            bool started = false;
            bool reloadLocked = false;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new InvalidOperationException("Exit Play Mode before starting Varonia Build.");

                var job = CreateBuildJob(window, gameId, install, serial);
                if (!job.Build && !job.Zip && !job.Copy) return;
                SelectDlcs(job, window);
                await Task.Run(() => CheckBuildInputs(job));

                if (!EditorUtility.DisplayDialog("Varonia Build", BuildSummary(job), "Start", "Cancel"))
                    return;
                if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer)
                    throw new InvalidOperationException("Unity started another operation.");

                EditorApplication.LockReloadAssemblies();
                reloadLocked = true;
                started = true;
                PipelineTimings.ResetAll();
                LastBuildReport = null;
                LastBuildMessages = null;
                if (window != null) window.savelog();

                if ((job.Build || job.Zip) && SupportsWindowsShortcut(job.Target))
                {
                    step = "Windows Shortcuts";
                    await Task.Run(() => VaroniaBuildShortcut.Prepare(job.Directory, job.ProductName, job.Shortcuts, !job.Build));
                }

                if (job.Dlcs.Any(dlc => !dlc.UpToDate))
                {
                    step = "DLC";
                    await BuildDlcs(job);
                }

                if (job.Build)
                {
                    step = "Build";
                    var report = await BuildPlayer(job);
                    if (LastBuildReport != report) RecordBuildReport(report);
                    if (report.summary.result == BuildResult.Cancelled)
                    {
                        UnityEngine.Debug.Log("[VaroniaBuild] Build canceled.");
                        return;
                    }
                    if (report.summary.result != BuildResult.Succeeded)
                    {
                        var errors = (LastBuildMessages ?? new List<BuildMessage>()).Where(m => m.IsError).ToList();
                        PlayFailure();
                        Buildwindows.CloseWindow();
                        EditorApplication.delayCall += () => BuildErrorWindow.ShowErrors(report, errors);
                        return;
                    }
                }

                if (job.Install)
                {
                    step = "APK Installation";
                    await InstallLastApkAuto(job.PlayerPath, job.LaunchSerial);
                    return;
                }

                if (job.Build)
                {
                    step = "Metadata";
                    Buildwindows.SetState("METADATA", "Writing the changelog and version.json…", 0f, true);
                    await WriteBuildMetadata(job);
                }

                if (job.ProjectHasDlcs && (job.Build || job.Zip))
                {
                    step = "DLC";
                    CheckGameAccepts(job);
                    Buildwindows.SetState("DLC", "Copying the DLCs beside the game…", 0f, true);
                    Buildwindows.ShowWindow();
                    await Task.Run(() => InstallDlcs(job));
                }

                if (job.Zip)
                {
                    step = "Zip";
                    await ZipCore(job);
                    if (job.Dlcs.Length > 0) await ZipDlcs(job);
                }

                if (job.Copy)
                {
                    step = "Server Copy";
                    await CopyCore(job);
                }

                PlaySuccess();
                ShowSuccessReport();
            }
            catch (OperationCanceledException) when (step == "DLC")
            {
                UnityEngine.Debug.Log("[VaroniaBuild] DLC build canceled.");
            }
            catch (Exception e)
            {
                OnPipelineFault(step, e);
                PlayFailure();
                Buildwindows.CloseWindow();
                EditorUtility.DisplayDialog("Varonia Build · " + step, e.Message, "OK");
            }
            finally
            {
                PipelineTimings.DlcTimer.Stop();
                PipelineTimings.BuildTimer.Stop();
                PipelineTimings.ZipTimer.Stop();
                PipelineTimings.CopyTimer.Stop();
                try
                {
                    if (started) Buildwindows.CloseWindow();
                }
                finally
                {
                    pipelineRunning = false;
                    if (reloadLocked) EditorApplication.UnlockReloadAssemblies();
                }
            }
        }

        static BuildJob CreateBuildJob(VaroniaBuild window, string gameId, bool install, string serial)
        {
            if (string.IsNullOrWhiteSpace(gameId))
                gameId = File.ReadAllText(Path.Combine(Application.streamingAssetsPath, "GameID.txt"));
            gameId = gameId.Trim();
            if (!int.TryParse(gameId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("GameID.txt must contain a numeric ID.");

            string output = DefaultBuildDirectory;
            if (string.IsNullOrWhiteSpace(output))
                throw new InvalidOperationException("Choose a build folder in Advanced Options.");

            var activeTarget = EditorUserBuildSettings.activeBuildTarget;
            var target = activeTarget == BuildTarget.Android ? BuildTarget.Android : BuildTarget.StandaloneWindows64;
            if (install && target != BuildTarget.Android)
                throw new InvalidOperationException("Select the Android target before using Build & Install or Build & Run.");

            string product = Application.productName;
            string directory = Path.GetFullPath(output);
            var job = new BuildJob
            {
                GameId = gameId,
                Directory = directory,
                ProductName = product,
                PlayerPath = Path.Combine(directory, product + (target == BuildTarget.Android ? ".apk" : ".exe")),
                Target = target,
                Build = install || window.BuildEnabled,
                Zip = !install && window.ZipBuild,
                VerifyZip = VaroniaBuildArtifacts.VerifyZip,
                Copy = !install && window.CopyToServer,
                Install = install,
                LaunchSerial = serial,
                KeepSameDayBuilds = window != null && window.DontOverwriteSameDay,
                Beta = window != null && window.BetaVersion,
                Lts = window != null && window.LTS,
                Version = DateTime.Now.ToString("yyyy.M.d", CultureInfo.InvariantCulture),
                Changelog = window != null ? window.BuildChangelogText(gameId) : "",
                Shortcuts = window != null && window.createWindowsShortcut && SupportsWindowsShortcut(target)
                    ? window.windowsShortcuts.ToArray() : Array.Empty<WindowsBuildShortcut>(),
                SevenZipPath = EditorPrefs.GetString("VBO_7ZipPath"),
                ContentRoot = EditorPrefs.GetString("VBO_ContentSourcePath"),
                ServerRoot = EditorPrefs.GetString("VBO_BuildServerPath")
            };

            var configuredScenes = EditorBuildSettings.scenes;
            job.Scenes = GetBuildScenes(configuredScenes);
            if (job.Build)
            {
                if (configuredScenes.Any(scene => !scene.enabled && IsBootstrapScene(scene.path)) &&
                    !job.Scenes.Any(IsBootstrapScene))
                    throw new InvalidOperationException("00_Bootstrap is disabled in the build scene list.");

                if (job.Scenes.Length == 0)
                    throw new InvalidOperationException("No scenes are enabled in the build settings.");
                foreach (string scene in job.Scenes)
                {
                    if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scene) == null)
                        throw new FileNotFoundException("Build scene not found: " + scene, scene);
                }
            }

            return job;
        }

        internal static string[] GetBuildScenes(EditorBuildSettingsScene[] settings)
        {
            return settings.Where(scene => scene.enabled)
                .OrderBy(scene => IsBootstrapScene(scene.path) ? 0 : 1)
                .Select(scene => scene.path)
                .ToArray();
        }

        static bool IsBootstrapScene(string path) =>
            string.Equals(Path.GetFileName(path), "00_Bootstrap.unity", StringComparison.OrdinalIgnoreCase);

        static void CheckBuildInputs(BuildJob job)
        {
            if ((job.Build || job.Zip) && VaroniaBuildShortcut.GetValidationError(job.Shortcuts) is string shortcutError)
                throw new InvalidOperationException(shortcutError);

            if (job.Build && job.Copy && !job.Zip)
                throw new InvalidOperationException("Enable Zip to publish this new build. Copy to Server alone republishes the existing Game.zip.");

            if (job.Zip)
            {
                job.SevenZipPath = VaroniaBuildArtifacts.ResolveSevenZip(job.SevenZipPath);
                if (!job.Build && !File.Exists(job.PlayerPath))
                    throw new FileNotFoundException("Existing build not found: " + job.PlayerPath, job.PlayerPath);
            }

            if ((job.Zip || job.Copy) && !string.IsNullOrWhiteSpace(job.ContentRoot))
            {
                job.ContentDirectory = Path.Combine(Path.GetFullPath(job.ContentRoot), job.ProductName);
                if (job.Zip && !Directory.Exists(Path.GetDirectoryName(job.ContentDirectory)))
                    throw new DirectoryNotFoundException("Content folder unavailable: " + job.ContentRoot);
                job.HasContent = job.Zip && Directory.Exists(job.ContentDirectory);
            }

            if (!job.Copy) return;
            if (string.IsNullOrWhiteSpace(job.ServerRoot))
                throw new InvalidOperationException("Configure the server folder before copying.");
            job.ServerRoot = Path.GetFullPath(job.ServerRoot);
            if (!Directory.Exists(job.ServerRoot))
                throw new DirectoryNotFoundException("Server folder unavailable: " + job.ServerRoot);
            if (!job.Zip)
                VaroniaBuildArtifacts.ValidateGameArchive(job.GameArchive, job.GameId);
        }

        static string BuildSummary(BuildJob job)
        {
            var steps = new List<string>();
            if (job.Dlcs.Any(dlc => !dlc.UpToDate)) steps.Add("DLC");
            if (job.Build) steps.Add("Build");
            if (job.Zip) steps.Add(job.VerifyZip ? "Zip" : "Zip (not verified)");
            if (job.Copy) steps.Add("Copy to Server");
            if (job.Install) steps.Add(string.IsNullOrEmpty(job.LaunchSerial) ? "Install APK" : "Install & Run");
            string firstScene = job.Build ? "\nStartup scene: " + Path.GetFileNameWithoutExtension(job.Scenes[0]) : "";
            string server = job.Copy ? "\nServer destination: " + Path.Combine(job.ServerRoot, job.GameId, job.ServerVersion) : "";
            return $"Steps: {string.Join(" → ", steps)}\nTarget: {job.Target}\nFolder: {job.Directory}{firstScene}{server}{DlcSummary(job)}";
        }

        internal static void RecordBuildReport(BuildReport report)
        {
            LastBuildReport = report;
            LastBuildMessages = null;
            try
            {
                LastBuildMessages = BuildReportExtractor.Extract(report);
                BuildReportExtractor.LogToConsole(report, LastBuildMessages);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[VaroniaBuild] Could not extract the report: " + e.Message);
            }
        }

        static void ShowSuccessReport()
        {
            EditorApplication.delayCall += () => BuildErrorWindow.ShowSuccess();
        }

        static void PlaySuccess() => VaroniaBuildSounds.Play(success: true);
        static void PlayFailure() => VaroniaBuildSounds.Play(success: false);
        static void PlayStep()    => VaroniaBuildSounds.PlayStep();

        static async Task WriteBuildMetadata(BuildJob job)
        {
            var versionData = new
            {
                AppValue = int.Parse(job.GameId, CultureInfo.InvariantCulture),
                Version = job.Version,
                IsBeta = job.Beta,
                IsLTS = job.Lts,
            };
            string json = JsonConvert.SerializeObject(versionData, Formatting.Indented);

            await Task.WhenAll(
                RemoveGeneratedFolder(Path.Combine(job.Directory, job.ProductName + "_BackUpThisFolder_ButDontShipItWithYourGame")),
                RemoveGeneratedFolder(Path.Combine(job.Directory, job.ProductName + "_BurstDebugInformation_DoNotShip")));

            await Task.Run(() =>
            {
                string staging = CreatePackagingDirectory(job.Directory);
                try
                {
                    string changelog = Path.Combine(staging, "Changelog.txt");
                    string version = Path.Combine(staging, "version.json");
                    File.WriteAllText(changelog, job.Changelog);
                    File.WriteAllText(version, json);
                    VaroniaBuildArtifacts.ReplaceFile(changelog, Path.Combine(job.Directory, "Changelog.txt"));
                    VaroniaBuildArtifacts.ReplaceFile(version, Path.Combine(job.Directory, "version.json"));
                }
                finally
                {
                    VaroniaBuildArtifacts.CleanStaging(staging);
                }
            });
        }

        static async Task RemoveGeneratedFolder(string path)
        {
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (Directory.Exists(path)) Directory.Delete(path, true);
                    });
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (attempt == 5)
                        UnityEngine.Debug.LogWarning("[VaroniaBuild] Diagnostic folder retained: " + e.Message);
                    else
                        await Task.Delay(2000);
                }
            }
        }

        /// <summary>
        /// Génère le contenu texte du changelog pour le fichier Changelog.txt du build.
        /// Inclut le header (version, date, type) et le contenu structuré par catégories.
        /// </summary>
        string BuildChangelogText(string GameId)
        {
            string type = BetaVersion ? "BETA" : LTS ? "LTS" : "RELEASE";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("════════════════════════════════════════════════════════");
            sb.AppendLine($"  {Application.productName}  ·  v{DateTime.Now:yyyy.M.d}  ·  {type}");
            sb.AppendLine($"  Build {DateTime.Now:yyyy-MM-dd HH:mm}  ·  Game ID {GameId}");
            sb.AppendLine("════════════════════════════════════════════════════════");
            sb.AppendLine();

            // Parse les catégories depuis les champs sérialisés
            if (!string.IsNullOrEmpty(ChangelogAdded))
            {
                sb.AppendLine("✦ ADDED");
                foreach (var line in SplitLines(ChangelogAdded))
                    sb.AppendLine($"  • {line}");
                sb.AppendLine();
            }

            if (!string.IsNullOrEmpty(ChangelogChanged))
            {
                sb.AppendLine("✧ CHANGED");
                foreach (var line in SplitLines(ChangelogChanged))
                    sb.AppendLine($"  • {line}");
                sb.AppendLine();
            }

            if (!string.IsNullOrEmpty(ChangelogFixed))
            {
                sb.AppendLine("✔ FIXED");
                foreach (var line in SplitLines(ChangelogFixed))
                    sb.AppendLine($"  • {line}");
                sb.AppendLine();
            }

            if (!string.IsNullOrEmpty(ChangelogRemoved))
            {
                sb.AppendLine("✖ REMOVED");
                foreach (var line in SplitLines(ChangelogRemoved))
                    sb.AppendLine($"  • {line}");
                sb.AppendLine();
            }

            // Notes libres
            if (!string.IsNullOrEmpty(ChangelogNotes))
            {
                sb.AppendLine("─── Notes ───");
                sb.AppendLine(ChangelogNotes);
                sb.AppendLine();
            }

            return sb.ToString();
        }

        static string[] SplitLines(string text)
        {
            return text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                       .Select(l => l.Trim())
                       .Where(l => !string.IsNullOrEmpty(l))
                       .ToArray();
        }

        static async Task CopyCore(BuildJob job)
        {
            PipelineTimings.CopyTimer.Restart();
            Buildwindows.SetState("SERVER COPY", "Copying archives…", 0f, true);
            Buildwindows.ShowWindow();
            string destination = await Task.Run(() =>
            {
                string contentArchive = null;
                if (job.Zip ? job.HasContent : File.Exists(job.ContentArchive))
                    contentArchive = job.ContentArchive;
                else if (!job.Zip && job.ContentDirectory != null)
                {
                    string legacyContent = Path.Combine(job.ContentDirectory, VaroniaBuildArtifacts.ContentArchive);
                    if (File.Exists(legacyContent)) contentArchive = legacyContent;
                }

                return VaroniaBuildArtifacts.Publish(job.ServerRoot, job.GameId, job.ServerVersion,
                    job.KeepSameDayBuilds, job.GameArchive, contentArchive, VaroniaBuildArtifacts.DlcArchivesOf(job.GameArchive));
            });

            PipelineTimings.CopyTimer.Stop();
            NetworkPathProbe.Invalidate();
            UnityEngine.Debug.Log("[VaroniaBuild] Published: " + destination);
        }

        static string CreatePackagingDirectory(string directory)
        {
            string path = Path.Combine(directory, VaroniaBuildArtifacts.PackagingFolder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        static async Task ZipCore(BuildJob job)
        {
            PipelineTimings.ZipTimer.Restart();
            Buildwindows.SetState("PACKAGING", "Preparing temporary archives…", 0f, true);
            Buildwindows.ShowWindow();

            string staging = await Task.Run(() => CreatePackagingDirectory(job.Directory));
            bool preserveStaging = false;
            try
            {
                if (job.HasContent)
                {
                    string content = Path.Combine(staging, VaroniaBuildArtifacts.ContentArchive);
                    await RunZip(job.SevenZipPath, job.ContentDirectory,
                        $"a -tzip -bsp1 -bso0 \"{content}\" * -x!\"{VaroniaBuildArtifacts.ContentArchive}\"",
                        0f, 0.47f, "Compressing Content.zip…");
                }

                string game = Path.Combine(staging, VaroniaBuildArtifacts.GameArchive);
                string exclusions = $"-x!\"{VaroniaBuildArtifacts.GameArchive}\" -x!\"{VaroniaBuildArtifacts.ContentArchive}\" " +
                    $"-x!\"{VaroniaBuildArtifacts.PackagingFolder}\" " +
                    $"-x!\"{job.ProductName}_BackUpThisFolder_ButDontShipItWithYourGame\" " +
                    $"-x!\"{job.ProductName}_BurstDebugInformation_DoNotShip\"";
                if (job.ProjectHasDlcs) exclusions += $" -x!\"{VaroniaDlcFormat.Folder}\" -x!\"{VaroniaDlcFormat.Archive("*")}\"";
                await RunZip(job.SevenZipPath, job.Directory, $"a -tzip -bsp1 -bso0 \"{game}\" * {exclusions}",
                    job.HasContent ? 0.47f : 0f, 0.9f, "Compressing Game.zip…");
                if (job.VerifyZip)
                    await RunZip(job.SevenZipPath, job.Directory, $"t -bso0 \"{game}\"",
                        0.9f, 0.97f, "Verifying Game.zip…");

                if (job.Copy)
                    await Task.Run(() => VaroniaBuildArtifacts.ValidateGameArchive(game, job.GameId));

                preserveStaging = true;
                await Task.Run(() => VaroniaBuildArtifacts.InstallArchives(staging, job.Directory, job.HasContent));
                preserveStaging = false;
                PlayStep();
            }
            finally
            {
                if (preserveStaging)
                    UnityEngine.Debug.LogWarning("[VaroniaBuild] Temporary archives available for recovery: " + staging);
                else
                    await Task.Run(() => VaroniaBuildArtifacts.CleanStaging(staging));

                PipelineTimings.ZipTimer.Stop();
            }
        }

        static async Task RunZip(string exe, string folder, string args, float from, float to, string label)
        {
            Buildwindows.SetState("PACKAGING", label, from);
            var start = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = folder,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using (var process = Process.Start(start))
            {
                if (process == null) throw new IOException("Could not start 7-Zip.");
                Task progress = Task.Run(() => ReadZipProgress(process.StandardOutput, from, to));
                Task<string> errors = process.StandardError.ReadToEndAsync();
                while (!process.HasExited) await Task.Delay(100);
                await progress;
                string error = (await errors).Trim();
                if (process.ExitCode != 0)
                    throw new IOException($"{label} 7-Zip returned exit code {process.ExitCode}. {error}");
            }

            Buildwindows.Progress = to;
        }

        static void ReadZipProgress(StreamReader reader, float from, float to)
        {
            var token = new System.Text.StringBuilder(32);
            int character;
            while ((character = reader.Read()) != -1)
            {
                if (character == '\r' || character == '\n' || character == '\b')
                {
                    ParseToken(token.ToString(), from, to);
                    token.Clear();
                }
                else if (token.Length < 512)
                    token.Append((char)character);
            }

            if (token.Length > 0) ParseToken(token.ToString(), from, to);
        }

        static void ParseToken(string raw, float from, float to)
        {
            foreach (string part in raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = part.Trim();
                if (p.EndsWith("%") && int.TryParse(p.TrimEnd('%'), out int pct))
                {
                    Buildwindows.Progress = from + Mathf.Clamp01(pct / 100f) * (to - from);
                    return;
                }
            }
        }

        /// <summary>Build & Run (appelé par le Device Monitor) : build l'APK, l'installe
        /// sur le device cible puis lance l'app. Sans zip / copie serveur / changelog.</summary>
        public static void BuildAndRun(string serial)
        {
            BeginPipeline(null, null, true, serial);
        }

        /// <summary>Install seul du dernier APK buildé sur un device précis (Device Monitor),
        /// sans build ni lancement. Réapplique le droit storage après l'install.</summary>
        public static void InstallOnDevice(string serial)
        {
            if (PipelineBusy)
            {
                UnityEngine.Debug.LogWarning("[VaroniaBuild] A Varonia operation is already in progress.");
                return;
            }

            string apk = ApkPath();
            if (!File.Exists(apk))
            {
                EditorUtility.DisplayDialog("Install APK", "APK not found:\n" + apk + "\n\nBuild for Android first.", "OK");
                return;
            }

            var devices = AdbListDevices(out string err);
            if (devices == null || devices.Count == 0)
            {
                EditorUtility.DisplayDialog("Install APK",
                    devices == null ? ("ADB error: " + err) : "No ADB devices connected.", "OK");
                return;
            }

            var target = devices.Where(d => d.serial == serial).ToList();
            if (target.Count == 0)
            {
                EditorUtility.DisplayDialog("Install APK", $"Device {serial} is unavailable. Check its connection.", "OK");
                return;
            }

            InstallApkOnDevices(apk, target);
        }

        static Task<BuildReport> BuildPlayer(BuildJob job)
        {
            var result = new TaskCompletionSource<BuildReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            PipelineTimings.BuildTimer.Restart();
            Buildwindows.SetState("BUILD", "Starting the Unity build…", 0f, indeterminate: true);
            Buildwindows.ShowWindow(large: true);
            EditorUtility.ClearProgressBar();

            EditorApplication.delayCall += () =>
            {
                try
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer)
                        throw new InvalidOperationException("Unity started another operation.");

                    Directory.CreateDirectory(job.Directory);
                    Buildwindows.YieldToUnityProgress();
                    result.SetResult(BuildPipeline.BuildPlayer(job.Scenes, job.PlayerPath, job.Target, BuildOptions.None));
                }
                catch (Exception e)
                {
                    result.SetException(e);
                }
                finally
                {
                    PipelineTimings.BuildTimer.Stop();
                    Buildwindows.EndYieldToUnityProgress();
                }
            };

            return result.Task;
        }

        // ─── ADB install (Android) ─────────────────────────────────────────────────

        struct AdbDevice
        {
            public string serial, model;
            public override string ToString() => string.IsNullOrEmpty(model) ? serial : $"{serial} ({model})";
        }

        internal static string ApkPath()
        {
            string directory = DefaultBuildDirectory;
            return string.IsNullOrEmpty(directory) ? "" : Path.Combine(directory, Application.productName + ".apk");
        }

        // Bouton "Install" : choix du device si plusieurs.
        void InstallLastApk()
        {
            string apk = ApkPath();
            if (!File.Exists(apk))
            {
                EditorUtility.DisplayDialog("Install APK", "APK not found:\n" + apk + "\n\nBuild for Android first.", "OK");
                return;
            }

            var devices = AdbListDevices(out string err);
            if (devices == null) { EditorUtility.DisplayDialog("Install APK", "ADB error:\n" + err + "\n\n(adb must be on PATH)", "OK"); return; }
            if (devices.Count == 0) { EditorUtility.DisplayDialog("Install APK", "No ADB devices connected.", "OK"); return; }
            if (devices.Count == 1) { InstallApkOnDevices(apk, devices); return; }

            var menu = new GenericMenu();
            foreach (var d in devices)
            {
                var single = new List<AdbDevice> { d };
                menu.AddItem(new GUIContent(d.ToString()), false, () => InstallApkOnDevices(apk, single));
            }
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("→ All devices"), false, () => InstallApkOnDevices(apk, devices));
            menu.ShowAsContext();
        }

        // Après "Build & Install" : installe sur tous les devices connectés (auto).
        static async Task InstallLastApkAuto(string apk, string launchSerial)
        {
            if (!File.Exists(apk))
            {
                EditorUtility.DisplayDialog("Install APK", "APK not found after the build:\n" + apk, "OK");
                PlayFailure();
                return;
            }

            var devices = AdbListDevices(out string err);
            if (devices == null || devices.Count == 0)
            {
                EditorUtility.DisplayDialog("Install APK",
                    devices == null ? ("ADB error: " + err) : "The build succeeded. Connect an ADB device to install the APK.", "OK");
                return;
            }

            // Build & Run : on cible uniquement le device demandé par le Device Monitor
            if (!string.IsNullOrEmpty(launchSerial))
            {
                devices = devices.Where(d => d.serial == launchSerial).ToList();
                if (devices.Count == 0)
                    throw new InvalidOperationException("The selected headset has disconnected: " + launchSerial);
            }

            await InstallApkOnDevicesCore(apk, devices, launchSerial);
        }

        // Un 'async void' n'a personne pour observer ses exceptions : une erreur arrêtait le
        // pipeline net, sans message, fenêtre de progression figée. Le corps est isolé dans
        // InstallApkOnDevicesCore et toute exception remonte ici vers OnPipelineFault.
        static async void InstallApkOnDevices(string apk, List<AdbDevice> targets)
        {
            if (PipelineBusy) return;
            pipelineRunning = true;
            try { await InstallApkOnDevicesCore(apk, targets, null); }
            catch (Exception e) { OnPipelineFault("InstallApkOnDevices", e); }
            finally { pipelineRunning = false; }
        }

        static async Task InstallApkOnDevicesCore(string apk, List<AdbDevice> targets, string launchSerial)
        {
            Buildwindows.SetState("INSTALL", "Installing the APK…", 0f, indeterminate: true);
            Buildwindows.ShowWindow();

            // Capture sur le thread principal (interdit dans un Task.Run)
            string packageId = Application.identifier;

            int ok = 0, fail = 0;
            var sb = new System.Text.StringBuilder();
            foreach (var d in targets)
            {
                Buildwindows.SetState("INSTALL", $"Installing on {(string.IsNullOrEmpty(d.model) ? d.serial : d.model)}…", 0f, indeterminate: true);
                var res = await Task.Run(() => AdbRun(d.serial, $"install -r \"{apk}\""));
                bool success = res.code == 0 && (res.outp.Contains("Success") || res.err.Contains("Success"));
                if (success)
                {
                    ok++;
                    sb.AppendLine($"✓ {d}");
                    // Le droit storage saute a chaque reinstall -> on le reapplique systematiquement
                    string serial = d.serial;
                    await Task.Run(() => AdbRun(serial, $"shell appops set {packageId} MANAGE_EXTERNAL_STORAGE allow"));
                }
                else
                {
                    fail++;
                    string msg = string.IsNullOrEmpty(res.err) ? res.outp : res.err;
                    sb.AppendLine($"✗ {d} : {msg.Trim()}");
                }
            }

            // Build & Run : droits storage (perdus à chaque réinstall) puis lancement de l'app
            if (fail == 0 && !string.IsNullOrEmpty(launchSerial))
            {
                string pkg = Application.identifier;
                Buildwindows.SetState("RUN", "Launching the app…", 0f, indeterminate: true);
                await Task.Run(() => AdbRun(launchSerial, $"shell monkey -p {pkg} 1"));
                UnityEngine.Debug.Log($"[VaroniaBuild] Build & Run : Launched {pkg} on {launchSerial}");
                Buildwindows.CloseWindow();
                PlaySuccess();
                return; // pas de dialog bloquant : l'app tourne deja dans le casque
            }

            Buildwindows.CloseWindow();
            if (fail == 0) PlaySuccess(); else PlayFailure();
            EditorUtility.DisplayDialog("Install APK", $"{ok} OK / {fail} failure(s)\n\n{sb}", "OK");
        }

        static List<AdbDevice> AdbListDevices(out string err)
        {
            err = null;
            var res = AdbRun(null, "devices -l");
            if (res.code != 0) { err = string.IsNullOrEmpty(res.err) ? ("adb devices code " + res.code) : res.err; return null; }

            var list = new List<AdbDevice>();
            foreach (var raw in res.outp.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("List of devices") || line.StartsWith("*")) continue;
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || parts[1] != "device") continue;
                string model = "";
                for (int i = 2; i < parts.Length; i++)
                    if (parts[i].StartsWith("model:")) { model = parts[i].Substring("model:".Length); break; }
                list.Add(new AdbDevice { serial = parts[0], model = model });
            }
            return list;
        }

        static (int code, string outp, string err) AdbRun(string serial, string args)
        {
            string full = string.IsNullOrEmpty(serial) ? args : ("-s " + serial + " " + args);
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "adb", Arguments = full,
                    UseShellExecute = false, RedirectStandardOutput = true,
                    RedirectStandardError = true, CreateNoWindow = true,
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return (-1, "", "Process.Start returned null");
                    // DEADLOCK DE TAMPON DE PIPE ÉVITÉ : lire ReadToEnd stdout puis stderr
                    // séquentiellement bloque si adb remplit le tampon stderr (~4 Ko) avant de
                    // fermer stdout — chacun attend l'autre et le WaitForExit ne se déclenche jamais.
                    // On lit donc les deux flux en parallèle, puis on borne réellement l'attente.
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(180000))
                    {
                        try { p.Kill(); } catch { }
                        return (-1, SafeRead(outTask), "ADB timed out after 180 seconds: " + SafeRead(errTask));
                    }
                    // WaitForExit(int) ne garantit pas la fin des lectures asynchrones : on les attend.
                    Task.WaitAll(new Task[] { outTask, errTask }, 5000);
                    return (p.ExitCode, SafeRead(outTask), SafeRead(errTask));
                }
            }
            catch (Exception ex)
            {
                return (-1, "", "ADB is missing or returned an error: " + ex.Message);
            }
        }

        static string SafeRead(Task<string> t)
            => t.IsCompleted && !t.IsFaulted ? t.Result : "";
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  Buildwindows — fenêtre de progression
    // ═════════════════════════════════════════════════════════════════════════

    public class Buildwindows : EditorWindow
    {
        public static string StepLabel     = "BUILD";
        public static string SubLabel      = "";
        public static float  Progress      = 0f;
        public static bool   Indeterminate = false;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        static readonly IntPtr HWND_TOPMOST   = new IntPtr(-1);
        static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010;

        private const string ProgressWindowTitle = "Varonia Build · Progress";
        bool _topmost;
        static bool s_yieldToUnity;
        static bool s_shaderMilestoneShown;
        static int s_buildThreadId;
        static bool s_repaintingMilestone;
        static MethodInfo s_repaintImmediately = typeof(EditorWindow).GetMethod(
            "RepaintImmediately", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, Type.EmptyTypes, null);

        static readonly Color colBg          = new Color(0.11f, 0.11f, 0.14f, 1f);
        static readonly Color colAccent      = new Color(0.30f, 0.85f, 0.65f, 1f);
        static readonly Color colAccentDim   = new Color(0.30f, 0.85f, 0.65f, 0.15f);
        static readonly Color colTextPrimary = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color colTextSecond  = new Color(0.55f, 0.55f, 0.62f, 1f);
        static readonly Color colBarBg       = new Color(1f, 1f, 1f, 0.07f);
        private static Texture2D _cachedTagTex;

        public static void SetState(string step, string sub, float progress, bool indeterminate = false)
        {
            StepLabel = step; SubLabel = sub; Progress = Mathf.Clamp01(progress); Indeterminate = indeterminate;
            foreach (var window in Resources.FindObjectsOfTypeAll<Buildwindows>())
            {
                if (s_yieldToUnity && TryRepaintMilestone(window)) continue;
                window.Repaint();
            }
        }

        internal static void ReportUnityMilestone(string step, string detail)
        {
            if (!s_yieldToUnity || System.Threading.Thread.CurrentThread.ManagedThreadId != s_buildThreadId) return;
            if (StepLabel == step && SubLabel == detail) return;
            SetState(step, detail, 0f, indeterminate: true);
        }

        internal static void ReportUnityShaderMilestone()
        {
            if (!s_yieldToUnity || s_shaderMilestoneShown ||
                System.Threading.Thread.CurrentThread.ManagedThreadId != s_buildThreadId) return;
            s_shaderMilestoneShown = true;
            ReportUnityMilestone("SHADERS", "Preparing shader variants…");
        }

        static bool TryRepaintMilestone(Buildwindows window)
        {
            // A synchronous player build can defer scheduled repaints. Redraw just this
            // window at build callbacks and fall back to a normal repaint on other editors.
            if (s_repaintImmediately == null || s_repaintingMilestone) return false;

            s_repaintingMilestone = true;
            try
            {
                s_repaintImmediately.Invoke(window, null);
                return true;
            }
            catch (Exception e)
            {
                s_repaintImmediately = null;
                UnityEngine.Debug.LogWarning("[VaroniaBuild] Immediate refresh unavailable: " +
                    (e.InnerException ?? e).Message);
                return false;
            }
            finally
            {
                s_repaintingMilestone = false;
            }
        }

        static bool SetProgressWindowTopmost(bool topmost)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) return false;
            IntPtr hwnd = FindWindow(null, ProgressWindowTitle);
            return hwnd != IntPtr.Zero && SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
                0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public static void ShowWindow(bool large = false)
        {
            float W = large ? 680 : 540, H = large ? 220 : 148;
            var w = GetWindow<Buildwindows>(true, ProgressWindowTitle);
            w.minSize = w.maxSize = new Vector2(W, H);
            w.position = new Rect(Screen.currentResolution.width / 2f - W / 2f, Screen.currentResolution.height / 2f - H / 2f, W, H);
        }

        public static void CloseWindow()
        {
            if (!HasOpenInstances<Buildwindows>()) return;
            SetProgressWindowTopmost(false);
            foreach (var window in Resources.FindObjectsOfTypeAll<Buildwindows>())
                window.Close();
        }

        /// <summary>Réserve le centre de l’écran à la progression native de Unity.</summary>
        public static void YieldToUnityProgress()
        {
            s_buildThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            s_shaderMilestoneShown = false;
            s_yieldToUnity = true;
            SetProgressWindowTopmost(false);
            foreach (var w in Resources.FindObjectsOfTypeAll<Buildwindows>())
            {
                w._topmost = false;
                var p = w.position;
                Rect desktop = UnityEditorInternal.InternalEditorUtility.GetBoundsOfDesktopAtPoint(p.center);
                w.position = new Rect(p.x, desktop.yMin + 60f, p.width, p.height);
            }
        }

        /// <summary>Fin du build Unity : la fenêtre repasse au premier plan pour les étapes zip / copie serveur.</summary>
        public static void EndYieldToUnityProgress()
        {
            s_yieldToUnity = false;
            foreach (var w in Resources.FindObjectsOfTypeAll<Buildwindows>())
            {
                w._topmost = false;
                w.Repaint();
            }
        }

        void OnEnable()          => _topmost = false;
        void OnInspectorUpdate() => Repaint();

        void OnGUI()
        {
            if (!_topmost && !s_yieldToUnity)
                _topmost = SetProgressWindowTopmost(true);

            float W = position.width, H = position.height;
            EditorGUI.DrawRect(new Rect(0, 0, W, H), colBg);
            EditorGUI.DrawRect(new Rect(0, 0, W, 2), colAccent);

            GUILayout.Space(16);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(20);
            GUILayout.Label("VARONIA BUILD", new GUIStyle { fontSize = 13, fontStyle = FontStyle.Bold, normal = { textColor = colTextPrimary }, padding = new RectOffset(0, 0, 2, 2) });
            GUILayout.FlexibleSpace();

            if (_cachedTagTex == null) { _cachedTagTex = new Texture2D(1, 1, TextureFormat.RGBA32, false); _cachedTagTex.SetPixel(0, 0, colAccentDim); _cachedTagTex.Apply(); _cachedTagTex.hideFlags = HideFlags.HideAndDontSave; }
            GUILayout.Label(StepLabel, new GUIStyle { fontSize = 9, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = colAccent, background = _cachedTagTex }, padding = new RectOffset(10, 10, 4, 4), margin = new RectOffset(0, 20, 0, 0) });
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(14);

            Rect barRect = GUILayoutUtility.GetRect(1, 10);
            barRect.x += 20; barRect.width -= 40;
            EditorGUI.DrawRect(barRect, colBarBg);

            if (Indeterminate)
            {
                float t = (float)(EditorApplication.timeSinceStartup % 1.4) / 1.4f;
                float segW = barRect.width * 0.32f, segX = barRect.x + (barRect.width + segW) * t - segW;
                float clampedX = Mathf.Clamp(segX, barRect.x, barRect.xMax), clampedW = Mathf.Clamp(segX + segW, barRect.x, barRect.xMax) - clampedX;
                EditorGUI.DrawRect(new Rect(clampedX, barRect.y, clampedW, barRect.height), colAccent);
                EditorGUI.DrawRect(new Rect(clampedX, barRect.y, clampedW, barRect.height * 0.4f), new Color(1f, 1f, 1f, 0.12f));
            }
            else
            {
                float fillW = Mathf.Max(0, barRect.width * Progress);
                if (fillW > 0) EditorGUI.DrawRect(new Rect(barRect.x, barRect.y, fillW, barRect.height), colAccent);
                EditorGUI.DrawRect(new Rect(barRect.x, barRect.y, fillW, barRect.height * 0.4f), new Color(1f, 1f, 1f, 0.08f));
            }

            GUILayout.Space(12);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(20);
            GUILayout.Label(SubLabel, new GUIStyle { fontSize = 10, normal = { textColor = colTextSecond }, padding = new RectOffset(0, 0, 2, 2) });
            GUILayout.FlexibleSpace();
            string progressLabel = s_yieldToUnity ? "Unity build progress" : Indeterminate ? "…" : $"{Mathf.RoundToInt(Progress * 100)} %";
            GUILayout.Label(progressLabel, new GUIStyle { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, normal = { textColor = colAccent }, padding = new RectOffset(0, 0, 2, 2) });
            GUILayout.Space(20);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(14);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  BuildErrorWindow — erreurs (échec) OU résumé succès (timings)
    // ═════════════════════════════════════════════════════════════════════════

    public class BuildErrorWindow : EditorWindow
    {
        enum Mode { Errors, Success }

        static Mode               _mode;
        static List<BuildMessage> _messages = new List<BuildMessage>();
        static BuildResult        _result;
        static double             _buildTimeSec;

        Vector2 _scroll;
        string  _filter = "";

        static readonly Color colBg          = new Color(0.11f, 0.11f, 0.14f, 1f);
        static readonly Color colAccent      = new Color(0.30f, 0.85f, 0.65f, 1f);
        static readonly Color colAccentDim   = new Color(0.30f, 0.85f, 0.65f, 0.15f);
        static readonly Color colError       = new Color(1f,    0.40f, 0.40f, 1f);
        static readonly Color colTextPrimary = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color colTextSecond  = new Color(0.55f, 0.55f, 0.62f, 1f);
        static readonly Color colTextMuted   = new Color(0.40f, 0.40f, 0.47f, 1f);
        static readonly Color colDivider     = new Color(1f,    1f,    1f,    0.06f);
        static readonly Color colCard        = new Color(0.15f, 0.15f, 0.19f, 1f);

        public static void ShowErrors(BuildReport report, List<BuildMessage> errorsOnly)
        {
            _mode = Mode.Errors;
            _messages = errorsOnly ?? new List<BuildMessage>();
            _result = BuildResult.Failed;
            _buildTimeSec = report != null ? report.summary.totalTime.TotalSeconds : 0;
            var w = GetWindow<BuildErrorWindow>(true, "Build Report");
            w.minSize = new Vector2(700, 460);
            w.Show();
        }

        public static void ShowSuccess()
        {
            _mode = Mode.Success;
            _messages = new List<BuildMessage>();
            _result = BuildResult.Succeeded;
            var w = GetWindow<BuildErrorWindow>(true, "Build Report");
            w.minSize = new Vector2(480, 300);
            w.maxSize = new Vector2(480, 300);
            w.Show();
        }

        void OnInspectorUpdate() => Repaint();

        void OnGUI()
        {
            if (_mode == Mode.Success) DrawSuccessView();
            else DrawErrorsView();
        }

        // ── Vue succès ───────────────────────────────────────────────────────

        void DrawSuccessView()
        {
            float W = position.width, H = position.height;
            EditorGUI.DrawRect(new Rect(0, 0, W, H), colBg);
            EditorGUI.DrawRect(new Rect(0, 0, W, 3), colAccent);

            GUILayout.Space(24);
            GUILayout.Label("✅  PIPELINE COMPLETE", new GUIStyle { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = colAccent } });
            GUILayout.Space(4);
            GUILayout.Label("All steps completed successfully", new GUIStyle { fontSize = 11, alignment = TextAnchor.MiddleCenter, normal = { textColor = colTextSecond } });

            GUILayout.Space(20);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(40);
            EditorGUILayout.BeginVertical();

            Rect cardRect = EditorGUILayout.BeginVertical();
            cardRect.x -= 4; cardRect.width += 8; cardRect.y -= 4; cardRect.height += 8;
            EditorGUI.DrawRect(cardRect, colCard);
            EditorGUI.DrawRect(new Rect(cardRect.x, cardRect.y, cardRect.width, 2), colAccent);

            GUILayout.Space(12);

            var bt = PipelineTimings.BuildTimer;
            var zt = PipelineTimings.ZipTimer;
            var ct = PipelineTimings.CopyTimer;

            var dt = PipelineTimings.DlcTimer;
            if (dt.ElapsedMilliseconds > 0) DrawTimingRow("🧩  DLC", PipelineTimings.Format(dt));
            if (bt.ElapsedMilliseconds > 0) DrawTimingRow("🛠️  Build", PipelineTimings.Format(bt));
            if (zt.ElapsedMilliseconds > 0) DrawTimingRow("📦  Zip",   PipelineTimings.Format(zt));
            if (ct.ElapsedMilliseconds > 0) DrawTimingRow("📤  Copy",  PipelineTimings.Format(ct));

            long totalMs = dt.ElapsedMilliseconds + bt.ElapsedMilliseconds + zt.ElapsedMilliseconds + ct.ElapsedMilliseconds;
            var totalTs = TimeSpan.FromMilliseconds(totalMs);
            string totalStr = totalTs.TotalMinutes >= 1 ? $"{(int)totalTs.TotalMinutes}m {totalTs.Seconds}s" : $"{totalTs.Seconds}.{totalTs.Milliseconds / 100}s";

            GUILayout.Space(4);
            Rect divR = GUILayoutUtility.GetRect(1, 1); divR.x += 12; divR.width -= 24;
            EditorGUI.DrawRect(divR, colDivider);
            GUILayout.Space(6);

            DrawTimingRow("⏱️  Total", totalStr, highlight: true);

            GUILayout.Space(12);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndVertical();
            GUILayout.Space(40);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(16);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Height(28), GUILayout.Width(100))) Close();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        void DrawTimingRow(string label, string value, bool highlight = false)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            GUILayout.Label(label, new GUIStyle { fontSize = 12, normal = { textColor = highlight ? colAccent : colTextPrimary }, padding = new RectOffset(0, 0, 3, 3) }, GUILayout.Width(160));
            GUILayout.FlexibleSpace();
            GUILayout.Label(value, new GUIStyle { fontSize = 12, fontStyle = highlight ? FontStyle.Bold : FontStyle.Normal, alignment = TextAnchor.MiddleRight, normal = { textColor = highlight ? colAccent : colTextSecond }, padding = new RectOffset(0, 0, 3, 3) });
            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();
        }

        // ── Vue erreurs ──────────────────────────────────────────────────────

        void DrawErrorsView()
        {
            float W = position.width, H = position.height;
            EditorGUI.DrawRect(new Rect(0, 0, W, H), colBg);
            EditorGUI.DrawRect(new Rect(0, 0, W, 3), colError);

            int errors = _messages.Count;

            GUILayout.Space(12);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            GUILayout.Label("❌  BUILD FAILED", new GUIStyle { fontSize = 18, fontStyle = FontStyle.Bold, normal = { textColor = colError } });
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{errors} error(s)  ·  {_buildTimeSec:F1}s", new GUIStyle { fontSize = 10, alignment = TextAnchor.MiddleRight, normal = { textColor = colTextMuted }, padding = new RectOffset(0, 0, 6, 0) });
            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(8);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            GUILayout.Label("🔍", new GUIStyle { fontSize = 10, normal = { textColor = colTextMuted }, padding = new RectOffset(0, 6, 4, 0) }, GUILayout.Width(20));
            _filter = EditorGUILayout.TextField(_filter, GUILayout.Height(20));
            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(8);
            Rect divRect = GUILayoutUtility.GetRect(1, 1);
            EditorGUI.DrawRect(divRect, colDivider);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            var filtered = _messages.Where(m =>
            {
                if (string.IsNullOrEmpty(_filter)) return true;
                return m.Content.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                       m.File.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0;
            }).ToList();

            if (filtered.Count == 0)
            {
                GUILayout.Space(40);
                GUILayout.Label("No errors to display", new GUIStyle { fontSize = 12, alignment = TextAnchor.MiddleCenter, normal = { textColor = colTextMuted } });
            }

            for (int i = 0; i < filtered.Count; i++)
                DrawMessageRow(filtered[i], i);

            EditorGUILayout.EndScrollView();

            GUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Copy Report to Clipboard", GUILayout.Height(26), GUILayout.Width(260)))
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"=== Varonia Build Report — {DateTime.Now:yyyy-MM-dd HH:mm} ===");
                sb.AppendLine($"Result: FAILED  |  Errors: {errors}");
                sb.AppendLine();
                foreach (var m in _messages)
                {
                    string loc = !string.IsNullOrEmpty(m.File) ? $" ({m.File}:{m.Line})" : "";
                    sb.AppendLine($"[ERR]{loc} {m.Content}");
                }
                EditorGUIUtility.systemCopyBuffer = sb.ToString();
                UnityEngine.Debug.Log("[VaroniaBuild] Report copied to clipboard.");
            }
            GUILayout.Space(16);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(8);
        }

        void DrawMessageRow(BuildMessage msg, int index)
        {
            Rect rowRect = EditorGUILayout.BeginHorizontal(GUILayout.MinHeight(28));
            if (index % 2 == 0) EditorGUI.DrawRect(rowRect, new Color(1, 1, 1, 0.02f));
            EditorGUI.DrawRect(new Rect(rowRect.x, rowRect.y, 3, rowRect.height), colError);

            GUILayout.Space(12);
            GUILayout.Label("●", new GUIStyle { fontSize = 11, fontStyle = FontStyle.Bold, normal = { textColor = colError }, padding = new RectOffset(0, 4, 4, 4) }, GUILayout.Width(16));

            if (!string.IsNullOrEmpty(msg.File))
            {
                string shortFile = msg.File.StartsWith("Assets/") ? msg.File.Substring(7) : msg.File;
                string fileLabel = msg.Line > 0 ? $"{shortFile}:{msg.Line}" : shortFile;
                if (GUILayout.Button(fileLabel, new GUIStyle { fontSize = 10, normal = { textColor = colAccent }, padding = new RectOffset(0, 0, 5, 4) }, GUILayout.Width(200)))
                {
                    var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(msg.File);
                    if (asset != null) AssetDatabase.OpenAsset(asset, msg.Line);
                }
                EditorGUIUtility.AddCursorRect(GUILayoutUtility.GetLastRect(), MouseCursor.Link);
            }
            else GUILayout.Space(200);

            string display = msg.Content;
            if (!string.IsNullOrEmpty(msg.File))
            {
                int colonIdx = display.IndexOf(": ", StringComparison.Ordinal);
                if (colonIdx >= 0 && colonIdx < display.Length - 2) display = display.Substring(colonIdx + 2);
            }
            GUILayout.Label(display, new GUIStyle { fontSize = 10, normal = { textColor = colTextPrimary }, padding = new RectOffset(4, 8, 5, 4), wordWrap = true });
            EditorGUILayout.EndHorizontal();
        }
    }
}

// ─── Utility ─────────────────────────────────────────────────────────────────

public static class FolderSearchUtility
{
    public static string[] FindFoldersByName(string folderName)
    {
        return AssetDatabase.FindAssets($"t:DefaultAsset {folderName}")
            .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
            .Where(path => AssetDatabase.IsValidFolder(path) && path.EndsWith("/" + folderName))
            .ToArray();
    }
}