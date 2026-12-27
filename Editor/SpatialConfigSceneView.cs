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
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
#if UNITY_2021_2_OR_NEWER
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine.UIElements;
#endif

namespace VaroniaBackOffice
{
    [InitializeOnLoad]
    public static class SpatialBoundarySceneOverlay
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

        /// <summary>World offsets shared by both contours. Play mode can use the calibrated polygon in place of the live rig.</summary>
        public static Func<Scene, (IReadOnlyList<(Vector3 Offset, string Label)> Edit, Vector3 PlayOffset, bool UseCalibratedBoundary)> PreviewOffsets { get; set; }

        /// <summary>Optional conversion of the configured boundary poses into the active scene's coordinates.</summary>
        public static Func<Scene, Matrix4x4?> PreviewSceneTransform { get; set; }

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

            Spatial spatial = GetSpatial() ?? (EditorApplication.isPlaying ? BackOfficeVaronia.Spatial : null);
            Vector2 referenceSize = SpatialConfigReflectionEditor.ReferenceRectSize;
            Matrix4x4 referencePose = SpatialConfigReflectionEditor.ReferenceRectPose;

            // Keep the play-area outline visible behind scene meshes and restore other tools' draw state.
            CompareFunction previousZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;
                using (new Handles.DrawingScope(Color.white, Matrix4x4.identity))
                {
                    Scene scene = SceneManager.GetActiveScene();
                    var offsets = PreviewOffsets?.Invoke(scene) ?? default;
                    float saturation = offsets.Edit != null && offsets.Edit.Count > 0 ? .5f : 1f;
                    Matrix4x4 calibratedPose = spatial != null ? CalibratedPose(spatial) : Matrix4x4.identity;
                    if (PreviewSceneTransform?.Invoke(scene) is Matrix4x4 sceneTransform)
                    {
                        referencePose = sceneTransform * referencePose;
                        calibratedPose = sceneTransform * calibratedPose;
                    }

                    if (EditorApplication.isPlaying)
                    {
                        Matrix4x4 playOffset = Matrix4x4.Translate(offsets.PlayOffset);
                        // A live rig pose is already in the current scene's coordinate frame.
                        Matrix4x4 playPose = offsets.UseCalibratedBoundary
                            ? playOffset * calibratedPose
                            : LiveRigPose() ?? calibratedPose;
                        DrawReferenceRect(referenceSize, playOffset * referencePose);
                        DrawSpatial(spatial, playPose, saturation);
                    }
                    else
                    {
                        DrawReferenceRect(referenceSize, referencePose);
                        DrawSpatial(spatial, calibratedPose, saturation);
                        if (offsets.Edit != null)
                        {
                            foreach (var preview in offsets.Edit)
                            {
                                Matrix4x4 offset = Matrix4x4.Translate(preview.Offset);
                                DrawReferenceRect(referenceSize, offset * referencePose);
                                Matrix4x4 boundaryPose = offset * calibratedPose;
                                DrawSpatial(spatial, boundaryPose, saturation);
                                if (!string.IsNullOrEmpty(preview.Label))
                                {
                                    var origin = (Vector3)(spatial != null ? boundaryPose : offset * referencePose).GetColumn(3);
                                    Handles.Label(origin + Vector3.up * .15f, preview.Label, EditorStyles.whiteBoldLabel);
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                Handles.zTest = previousZTest;
            }
        }

        /// <summary>Pose used by the Scene view overlay for the calibrated boundary.</summary>
        public static bool TryGetCalibratedPose(out Matrix4x4 pose)
        {
            CheckDisk();
            var spatial = GetSpatial() ?? (EditorApplication.isPlaying ? BackOfficeVaronia.Spatial : null);
            pose = spatial != null ? CalibratedPose(spatial) : Matrix4x4.identity;
            return spatial != null;
        }

        private static Matrix4x4 CalibratedPose(Spatial spatial) =>
            Matrix4x4.TRS(PosOf(spatial), RotOf(spatial), Vector3.one);

        private static Matrix4x4? LiveRigPose()
        {
            var backOffice = BackOfficeVaronia.Instance;
            return EditorApplication.isPlaying && backOffice && backOffice.Rig
                ? backOffice.Rig.localToWorldMatrix
                : null;
        }

        private static Color PreviewColor(Color color, float saturation)
        {
            if (saturation == 1f) return color;

            Color.RGBToHSV(color, out float h, out float s, out float v);
            Color muted = Color.HSVToRGB(h, s * saturation, v);
            muted.a = color.a;
            return muted;
        }

        private static void DrawReferenceRect(Vector2 size, Matrix4x4 pose)
        {
            float halfWidth = size.x * .5f;
            float halfDepth = size.y * .5f;
            using (new Handles.DrawingScope(new Color(1f, 1f, 1f, .85f), pose))
            {
                Handles.DrawAAPolyLine(4f,
                    new Vector3(-halfWidth, 0f, halfDepth),
                    new Vector3(halfWidth, 0f, halfDepth),
                    new Vector3(halfWidth, 0f, -halfDepth),
                    new Vector3(-halfWidth, 0f, -halfDepth),
                    new Vector3(-halfWidth, 0f, halfDepth));
            }
        }

        private static void DrawSpatial(Spatial spatial, Matrix4x4 localToWorld, float saturation)
        {
            if (spatial?.Boundaries == null) return;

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
                    world[i] = localToWorld.MultiplyPoint3x4(local);
                }
                world[n] = world[0]; // close loop

                Handles.color = PreviewColor(col, saturation);
                Handles.DrawAAPolyLine(b.MainBoundary ? 5f : 3f, world);

                for (int i = 0; i < n; i++)
                {
                    float s = HandleUtility.GetHandleSize(world[i]) * 0.06f;
                    Handles.SphereHandleCap(0, world[i], Quaternion.identity, s, EventType.Repaint);
                }

                if (b.Obstacles != null)
                {
                    Handles.color = PreviewColor(new Color(1f, 0.55f, 0.12f, 1f), saturation);
                    for (int oi = 0; oi < b.Obstacles.Count; oi++)
                    {
                        Obstacle_ o = b.Obstacles[oi];
                        if (o == null || o.Position == null) continue;
                        Vector3 wp = localToWorld.MultiplyPoint3x4(new Vector3(o.Position.x, o.Position.y, o.Position.z));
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
