// ============================================================================
// SpatialConfigSceneView.cs
// Draws the SpatialConfig boundaries in the Scene view. The Varonia menu and
// toolbar toggle share the same visibility preference.
//
// Standalone: works whether or not the SpatialConfig editor window is open.
//   • If the window IS open, the live (possibly-unsaved) config is drawn so the
//     scene reflects edits in real time.
//   • If it's closed, the boundary is loaded from the same JSON file the editor
//     uses (…/Varonia/NewSpatial.json).
//
// The Varonia menu and drawing also work on editors without toolbar overlays.
// ============================================================================
using System;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_2021_2_OR_NEWER
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine.UIElements;
#endif

namespace VaroniaBackOffice
{
    [InitializeOnLoad]
    internal static class SpatialBoundarySceneOverlay
    {
        private const string MenuPath = "Varonia/Show Boundary In Scene";
        private const string PrefKey = "VBO_ShowBoundaryInScene";
        private const double DiskCheckInterval = 1;

        private static Spatial _diskCache;
        private static string _cachedPath;
        private static DateTime _lastWriteUtc;
        private static long _fileLength;
        private static double _nextDiskCheck;
        private static bool _diskReadFailed;

        internal static event Action<bool> VisibilityChanged;
        internal static bool Enabled => EditorPrefs.GetBool(PrefKey, false);
        internal static string ConfigPath => Path.Combine(
            Application.persistentDataPath
                .Replace(Application.companyName + "/" + Application.productName, "Varonia"),
            "NewSpatial.json");

        static SpatialBoundarySceneOverlay()
        {
            if (Enabled) StartDrawing();
        }

        private static void StartDrawing()
        {
            _nextDiskCheck = 0;
            SceneView.duringSceneGui += OnScene;
            EditorApplication.update += CheckDisk;
        }

        [MenuItem(MenuPath, false, 100)]
        internal static void Toggle() => SetEnabled(!Enabled);

        internal static void SetEnabled(bool enabled)
        {
            if (Enabled == enabled) return;
            EditorPrefs.SetBool(PrefKey, enabled);
            if (enabled)
                StartDrawing();
            else
            {
                SceneView.duringSceneGui -= OnScene;
                EditorApplication.update -= CheckDisk;
            }

            Menu.SetChecked(MenuPath, enabled);
            VisibilityChanged?.Invoke(enabled);
            SceneView.RepaintAll();
        }

        [MenuItem(MenuPath, true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked(MenuPath, Enabled);
            return true;
        }

        /// <summary>Repaint the scene if the overlay is on (called by the editor on edit).</summary>
        public static void RequestRepaint()
        {
            if (Enabled) SceneView.RepaintAll();
        }

        // ─── Data source: live window first, else on-disk JSON ────────────────────
        private static Spatial GetSpatial()
        {
            var windows = Resources.FindObjectsOfTypeAll<SpatialConfigReflectionEditor>();
            if (windows != null)
            {
                for (int i = 0; i < windows.Length; i++)
                {
                    if (windows[i] == null) continue;
                    var live = windows[i].GetLiveSpatial();
                    if (live != null) return live;
                }
            }
            return _diskCache;
        }

        private static void CheckDisk()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < _nextDiskCheck) return;
            _nextDiskCheck = now + DiskCheckInterval;
            if (RefreshDisk(ConfigPath)) SceneView.RepaintAll();
        }

        private static bool RefreshDisk(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    bool hadCache = _diskCache != null;
                    _diskCache = null;
                    _cachedPath = null;
                    _diskReadFailed = false;
                    return hadCache;
                }

                DateTime lastWriteUtc = file.LastWriteTimeUtc;
                long length = file.Length;
                if (!_diskReadFailed && _cachedPath == path && _lastWriteUtc == lastWriteUtc && _fileLength == length)
                    return false;

                var spatial = JsonConvert.DeserializeObject<Spatial>(File.ReadAllText(path));
                if (spatial == null) throw new JsonSerializationException("NewSpatial.json ne contient aucun Spatial.");

                _diskCache = spatial;
                _cachedPath = path;
                _lastWriteUtc = lastWriteUtc;
                _fileLength = length;
                _diskReadFailed = false;
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
            {
                // Keep the last valid data if a writer has not finished yet, then retry.
                if (!_diskReadFailed)
                    Debug.LogWarning("[Varonia] Show Boundary In Scene: lecture JSON échouée — " + e.Message);
                _diskReadFailed = true;
                return false;
            }
        }

        // ─── Draw ────────────────────────────────────────────────────────────────
        private static void OnScene(SceneView sv)
        {
            if (Event.current.type != EventType.Repaint) return;

            Spatial spatial = GetSpatial();
            if (spatial == null || spatial.Boundaries == null) return;

            // Keep the play-area outline visible behind scene meshes and restore other tools' draw state.
            CompareFunction previousZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;
                using (new Handles.DrawingScope(Color.white, Matrix4x4.identity))
                    DrawSpatial(spatial);
            }
            finally
            {
                Handles.zTest = previousZTest;
            }
        }

        private static void DrawSpatial(Spatial spatial)
        {
            Vector3    origin = PosOf(spatial);
            Quaternion rot    = RotOf(spatial);

            for (int bi = 0; bi < spatial.Boundaries.Count; bi++)
            {
                Boundary_ b = spatial.Boundaries[bi];
                if (b == null || b.Points == null || b.Points.Count < 2) continue;

                Color col = (b.BoundaryColor != null)
                    ? new Color(b.BoundaryColor.x, b.BoundaryColor.y, b.BoundaryColor.z)
                    : Color.green;

                int n = b.Points.Count;
                Vector3[] world = new Vector3[n + 1];
                for (int i = 0; i < n; i++)
                {
                    Vector3_ p = b.Points[i];
                    Vector3 local = (p != null) ? new Vector3(p.x, p.y, p.z) : Vector3.zero;
                    world[i] = origin + rot * local;
                }
                world[n] = world[0]; // close loop

                Handles.color = col;
                Handles.DrawAAPolyLine(b.MainBoundary ? 5f : 3f, world);

                for (int i = 0; i < n; i++)
                {
                    float s = HandleUtility.GetHandleSize(world[i]) * 0.06f;
                    Handles.SphereHandleCap(0, world[i], Quaternion.identity, s, EventType.Repaint);
                }

                if (b.Obstacles != null)
                {
                    Handles.color = new Color(1f, 0.55f, 0.12f, 1f);
                    for (int oi = 0; oi < b.Obstacles.Count; oi++)
                    {
                        Obstacle_ o = b.Obstacles[oi];
                        if (o == null || o.Position == null) continue;
                        Vector3 wp = origin + rot * new Vector3(o.Position.x, o.Position.y, o.Position.z);
                        Handles.DrawWireDisc(wp, Vector3.up, Mathf.Max(0.1f, o.Scale * 0.3f));
                    }
                }
            }
        }

        // ─── Transform helpers (from the Spatial's own Sync fields) ───────────────
        private static Vector3 PosOf(Spatial s)
        {
            return s.SyncPos != null ? new Vector3(s.SyncPos.x, s.SyncPos.y, s.SyncPos.z) : Vector3.zero;
        }

        private static Quaternion RotOf(Spatial s)
        {
            if (s.SyncQuaterion == null) return Quaternion.identity;
            var q = s.SyncQuaterion;
            float sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (sq < 1e-6f) return Quaternion.identity;
            float k = 1f / Mathf.Sqrt(sq);
            return new Quaternion(q.x * k, q.y * k, q.z * k, q.w * k);
        }
    }

#if UNITY_2021_2_OR_NEWER
#if UNITY_2022_1_OR_NEWER
    [Overlay(typeof(SceneView), "Varonia/Boundary", "Varonia Boundary", true,
        defaultDockZone = DockZone.BottomToolbar, defaultDockPosition = DockPosition.Top,
        defaultLayout = Layout.HorizontalToolbar)]
#else
    [Overlay(typeof(SceneView), "Varonia/Boundary", "Varonia Boundary", true)]
#endif
    [Icon(SpatialBoundaryToolbar.IconPath)]
    internal sealed class SpatialBoundaryToolbar :
#if UNITY_6000_6_OR_NEWER
        Overlay
#else
        ToolbarOverlay
#endif
    {
        internal const string IconPath = "Packages/com.varonia.backofficeultimate/Editor/Resources/Icons/SceneBoundary.png";

#if UNITY_6000_6_OR_NEWER
        public override VisualElement CreatePanelContent() => new VisualElement();

        public override void OnCreated()
        {
            base.OnCreated();

            // The Overlay Menu already provides a native toggle. Keep its displayed state
            // available to Unity without creating a second visible control in the Scene view.
            var root = rootVisualElement;
            root.style.visibility = Visibility.Hidden;
            root.style.width = 0;
            root.style.height = 0;
            root.style.overflow = Overflow.Hidden;
            root.pickingMode = PickingMode.Ignore;
            EditorApplication.delayCall += ConnectVisibility;
        }

        public override void OnWillBeDestroyed()
        {
            EditorApplication.delayCall -= ConnectVisibility;
            displayedChanged -= SpatialBoundarySceneOverlay.SetEnabled;
            SpatialBoundarySceneOverlay.VisibilityChanged -= UpdateDisplayed;
            base.OnWillBeDestroyed();
        }

        private void ConnectVisibility()
        {
            // Unity restores an overlay's layout after OnCreated. Apply the boundary preference last.
            UpdateDisplayed(SpatialBoundarySceneOverlay.Enabled);
            displayedChanged += SpatialBoundarySceneOverlay.SetEnabled;
            SpatialBoundarySceneOverlay.VisibilityChanged += UpdateDisplayed;
        }

        private void UpdateDisplayed(bool enabled) => displayed = enabled;
#else
        private Button _collapsedButton;

        public SpatialBoundaryToolbar() : base(SpatialBoundaryToggle.Id) { }

        public override void OnCreated()
        {
            base.OnCreated();
            collapsedChanged += ConfigureCollapsedButton;
            SpatialBoundarySceneOverlay.VisibilityChanged += UpdateCollapsedTooltip;
            ConfigureCollapsedButton(collapsed);
        }

        public override void OnWillBeDestroyed()
        {
            collapsedChanged -= ConfigureCollapsedButton;
            SpatialBoundarySceneOverlay.VisibilityChanged -= UpdateCollapsedTooltip;
            base.OnWillBeDestroyed();
        }

        private void ConfigureCollapsedButton(bool isCollapsed)
        {
            _collapsedButton = isCollapsed ? rootVisualElement.Q("overlay-collapsed-content")?.Q<Button>() : null;
            if (_collapsedButton == null) return;

            // Present the collapsed toolbar as a single action, without Unity's popup affordance.
            var arrow = _collapsedButton.Q(className: "unity-icon-arrow");
            if (arrow != null) arrow.style.display = DisplayStyle.None;
            _collapsedButton.style.width = 32;
            _collapsedButton.style.justifyContent = Justify.Center;
            _collapsedButton.clickable = new Clickable(SpatialBoundarySceneOverlay.Toggle);
            UpdateCollapsedTooltip(SpatialBoundarySceneOverlay.Enabled);
        }

        private void UpdateCollapsedTooltip(bool enabled)
        {
            if (_collapsedButton != null)
                _collapsedButton.tooltip = enabled ? "Masquer la boundary" : "Afficher la boundary";
        }
#endif
    }

#if !UNITY_6000_6_OR_NEWER
    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class SpatialBoundaryToggle : EditorToolbarToggle
    {
        internal const string Id = "Varonia/BoundaryVisibility";

        public SpatialBoundaryToggle()
        {
            icon = EditorGUIUtility.IconContent(SpatialBoundaryToolbar.IconPath).image as Texture2D
                ?? EditorGUIUtility.IconContent("Grid.BoxTool").image as Texture2D;

            UpdateValue(SpatialBoundarySceneOverlay.Enabled);
            this.RegisterValueChangedCallback(evt => SpatialBoundarySceneOverlay.SetEnabled(evt.newValue));
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                SpatialBoundarySceneOverlay.VisibilityChanged += UpdateValue;
                UpdateValue(SpatialBoundarySceneOverlay.Enabled);
            });
            RegisterCallback<DetachFromPanelEvent>(_ =>
                SpatialBoundarySceneOverlay.VisibilityChanged -= UpdateValue);
        }

        private void UpdateValue(bool enabled)
        {
            SetValueWithoutNotify(enabled);
            tooltip = enabled ? "Masquer la boundary" : "Afficher la boundary";
        }
    }
#endif
#endif
}
