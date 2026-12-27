using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using VaroniaBackOffice;

namespace VBO_Ultimate.Runtime.Scripts.Input
{
    public class VaroniaWeaponTracking : MonoBehaviour
    {
#if UNITY_EDITOR
        /// <summary>Orange desktop Play supplies a virtual tracker; do not claim physical gun hardware.</summary>
        public static bool SkipHardwareForEditorSession { get; set; }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEditorHardwareOverride() => SkipHardwareForEditorSession = false;
#endif
        // ─── Registry global (pour TrackingSuppressionZone & autres) ──────────────
        // HashSet<> alloc-free pour iterate quand on cherche les armes actives.
        private static readonly HashSet<VaroniaWeaponTracking> s_active = new HashSet<VaroniaWeaponTracking>();
        public static IReadOnlyCollection<VaroniaWeaponTracking> ActiveInstances => s_active;

        /// <summary>
        /// Override externe pour forcer le tracking en "lost" indépendamment du
        /// hardware. Utilisé par <see cref="TrackingSuppressionZone"/> (holster, caisse,
        /// underwater, etc.). Plusieurs sources peuvent s'additionner via le counter
        /// : appelle <see cref="AddForceLost"/>/<see cref="RemoveForceLost"/>.
        /// </summary>
        public bool ExternalForceLost => _forceLostCounter > 0;
        private int _forceLostCounter;

        public void AddForceLost()    { _forceLostCounter++; }
        public void RemoveForceLost() { if (_forceLostCounter > 0) _forceLostCounter--; }

        private void OnEnable()
        {
            s_active.Add(this);
            if (weap != null && weap is CustomMQTTWeapon) weap.enabled = true;
        }

        private void OnDestroy()
        {
            if (weaponIndex >= 0) VaroniaWeaponRegistry.Release(weaponIndex);
        }
        private void OnDisable()
        {
            s_active.Remove(this);
            _forceLostCounter = 0;
            // Start ne se répète pas à la réactivation. Réserver le même slot tant
            // que son enfant Custom existe, mais couper les événements pendant la pause.
            if (weap != null && weap is CustomMQTTWeapon)
            {
                weap.enabled = false;
                return;
            }
            // Libère l'entrée réclamée pour qu'un futur spawn puisse la reprendre.
            if (weaponIndex >= 0) { VaroniaWeaponRegistry.Release(weaponIndex); weaponIndex = -1; }
        }

        // Slot runtime attribué au Start par VaroniaWeaponRegistry (position parmi les papas).
        // -1 = pas encore réclamé. N'est PLUS authoré dans l'inspector.
        public int weaponIndex { get; private set; } = -1;

        [Header("Sélection de l'arme")]
        [Tooltip("Si coché : cette arme prend le Controller choisi ci-dessous (1er papa non réclamé de ce type). " +
                 "Sinon : le device IsDefault, à défaut le premier papa libre de la liste.")]
        public bool forceId = false;
        [Tooltip("Controller ciblé quand 'forceId' est coché.")]
        public Controller forcedController = Controller.Unknown;

        [Header("Tracker")]
        public ItemTracking trackerFollower;

        [Header("Override AutoFind")]
        [Tooltip("Si activé, override autoFind du ItemTracking avec les paramètres ci-dessous.")]
        public bool overrideAutoFind = false;
        public enum TrackingParentMode {ThisTransform, DirectItemTracking }
        public TrackingParentMode parentTrackingMode = TrackingParentMode.ThisTransform;

        // ── SteamVR Override ──
#if STEAMVR_ENABLED
        public bool overriddenAutoFind = false;
        public string overriddenTargetSerial = "LHR-XXXXXXXX";
        public bool overriddenUseSerialFilter = false;
        public int overriddenTrackerIndex = 3;
        public Valve.VR.ETrackedDeviceClass overriddenTargetClass = Valve.VR.ETrackedDeviceClass.GenericTracker;
#endif

        // ── Backend Override ──
        public ItemTracking.TrackingBackend overriddenBackend = ItemTracking.TrackingBackend.OpenXR;

        // ── OpenXR Override ──
        public ItemTracking.OpenXRDeviceType overriddenOpenXRDeviceType = ItemTracking.OpenXRDeviceType.ViveTracker;
        public ItemTracking.ViveTrackerRole  overriddenViveTrackerRole  = ItemTracking.ViveTrackerRole.First;

        [Header("État du tracking (lecture seule)")]
        [SerializeField] private bool trackingLost = false;

        
        public _Weapon weap;
        


        private IEnumerator Start()
        {
#if UNITY_EDITOR
            if (SkipHardwareForEditorSession) yield break;
#endif
            yield return new WaitUntil(() => VaroniaWeapon.Instance != null);
            yield return new WaitUntil(() => BackOfficeVaronia.Instance != null && BackOfficeVaronia.Instance.config != null);

            // ── Réclame une arme (papa) dans le registry → slot stable + binding ──
            int slot = VaroniaWeaponRegistry.Claim(forceId, forcedController);
            if (slot < 0)
            {
                string what = forceId ? $"du Controller {forcedController}" : "libre";
                BackOfficeVaronia.ReportError($"Aucune arme {what} disponible dans GlobalConfig.Devices pour cette arme de scène ('{name}').");
                yield break;
            }
            weaponIndex = slot;

            // Alloue le slot d'input (grandit les tableaux + crée le device new-input-system).
            VaroniaInput.EnsureWeapon(slot);

            var binding = VaroniaWeaponRegistry.GetParent(slot);
            int controllerId = (int)binding.Controller;

            // The tracker child supplies the OpenXR role or the existing SteamVR identifier/index.
            var tracker = VaroniaWeaponRegistry.GetTracker(slot);
            if (tracker != null)
                ConfigureTracker(tracker);
            else
                BackOfficeVaronia.ReportError($"Tracker introuvable pour l'arme #{slot} ({binding.Controller}). Ajoute un enfant tracker (LinkParent = Identifier de l'arme) dans GlobalConfig.Devices.");

            if (binding.Controller == Controller.Custom)
            {
                if (tracker == null) yield break;
                GameObject device = null;
                try
                {
                    foreach (var other in BackOfficeVaronia.Instance.config.Devices)
                        if (other != binding && GlobalConfig.IsParent(other) && other.Identifier == binding.Identifier)
                            throw new System.InvalidOperationException("Identifiant MQTT déjà attribué à un autre périphérique.");
                    var profile = CustomWeaponProfile.Load(binding.CustomProfile);
                    var state = new CustomDeviceState(profile, binding.Identifier);
                    device = new GameObject("Custom • " + profile.name);
                    device.SetActive(false);
                    device.transform.SetParent(transform, false);
                    trackerFollower = device.AddComponent<ItemTracking>();
                    ApplyTrackerSettings();
                    var custom = device.AddComponent<CustomMQTTWeapon>();
                    weap = custom;
                    custom.beginRaycast = new GameObject("BeginRaycast").transform;
                    custom.beginRaycast.SetParent(device.transform, false);
                    custom.Bind(slot, binding, state, trackerFollower);
                    device.SetActive(true);
                }
                catch (System.Exception ex)
                {
                    if (device != null) Destroy(device);
                    BackOfficeVaronia.ReportError($"Custom #{slot} ({binding.CustomProfile}) — {ex.Message}");
                }
                yield break;
            }

            _WeaponInfo entry = VaroniaWeapon.Instance.GetWeaponById(controllerId);

            if (entry != null && entry.prefabWeapon != null)
            {
                GameObject spawned = Instantiate(entry.prefabWeapon, transform.position, transform.rotation, transform);
                VaroniaLog.Log($"#[VaroniaWeaponTracking] Weapon spawned for Controller ID: {controllerId}");

                weap = spawned.GetComponent<_Weapon>();

                // Bind le _WeaponInfo utilisé pour ce spawn → résout le cas "un même
                // prefab référencé par plusieurs SOs". Le _Weapon attend cet appel
                // (sinon il déclenche un fallback warning au frame suivant).
                if (weap != null) weap.Init(entry);

                if (trackerFollower == null)
                    trackerFollower = spawned.GetComponentInChildren<ItemTracking>();

                ApplyTrackerSettings();
            }
            else
            {
                Debug.LogWarning($"[VaroniaWeaponTracking] No weapon prefab found for Controller ID: {controllerId}");
            }
        }

        private void ConfigureTracker(WeaponBinding tracker)
        {
            bool useOpenXR = overrideAutoFind && overriddenBackend == ItemTracking.TrackingBackend.OpenXR;
#if STEAMVR_ENABLED
            var settings = VaroniaRuntimeSettings.Load();
            useOpenXR |= settings != null && !settings.enableSteamVR;
#else
            useOpenXR = true;
#endif
            overrideAutoFind = true;
            if (useOpenXR)
            {
                overriddenBackend = ItemTracking.TrackingBackend.OpenXR;
                overriddenOpenXRDeviceType = ItemTracking.OpenXRDeviceType.ViveTracker;
                overriddenViveTrackerRole = tracker.Role;
                VaroniaLog.Log($"[VaroniaWeaponTracking] slot={weaponIndex} : tracker OpenXR, rôle {tracker.Role}.");
                return;
            }

#if STEAMVR_ENABLED
            overriddenBackend = ItemTracking.TrackingBackend.SteamVR;
            bool preferIndex = settings != null && settings.defaultTrackerSource == TrackerTrackingSource.ForceSteamIndex;
            bool useIndex = preferIndex && tracker.ForceSteamId >= 0;
            bool useSerial = !preferIndex && !string.IsNullOrEmpty(tracker.Identifier);
            overriddenAutoFind = !useIndex;
            overriddenUseSerialFilter = useSerial;
            if (useIndex) overriddenTrackerIndex = tracker.ForceSteamId;
            if (useSerial) overriddenTargetSerial = tracker.Identifier;
#endif
        }

        private void ApplyTrackerSettings()
        {
            if (trackerFollower == null) return;

            // Toujours appliquer le mode de parenté
            trackerFollower.applyToParent = (parentTrackingMode == TrackingParentMode.ThisTransform);

            if (!overrideAutoFind) return;

            trackerFollower.backend = overriddenBackend;

#if STEAMVR_ENABLED
            if (trackerFollower.backend == ItemTracking.TrackingBackend.SteamVR)
            {
                trackerFollower.autoFind          = overriddenAutoFind;
                trackerFollower.targetSerial      = overriddenTargetSerial;
                trackerFollower.useSerialFilter   = overriddenUseSerialFilter;
                trackerFollower.trackerIndex      = overriddenTrackerIndex;
                trackerFollower.targetClass       = overriddenTargetClass;
            }
#endif

            if (trackerFollower.backend == ItemTracking.TrackingBackend.OpenXR)
            {
                trackerFollower.openXRDeviceType = overriddenOpenXRDeviceType;
                trackerFollower.viveTrackerRole  = overriddenViveTrackerRole;
                trackerFollower.Rescan();
            }
        }

        private void Update()
        {
            if (trackerFollower != null)
            {
                trackingLost = !trackerFollower.isTracking || ExternalForceLost;
                // Propage l'override vers ItemTracking pour affichage dans son custom editor
                // (pas d'effet runtime — purement visuel/diagnostic).
                trackerFollower.externalForceLost = ExternalForceLost;
            }
        }
    }
}
