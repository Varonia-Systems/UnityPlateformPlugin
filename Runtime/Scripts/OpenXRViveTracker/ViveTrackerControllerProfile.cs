#if OPENXR


using System.Collections.Generic;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.XR;
// Le layout « Pose » est enregistre par OpenXRInput.RegisterLayouts() : c'est celui du plugin
// OpenXR, sauf si USE_INPUT_SYSTEM_POSE_CONTROL est defini. Il faut le meme type ici, sinon
// GetChildControl<PoseControl>("devicePose") leve « Expected control 'devicePose' to be of type
// 'PoseControl' but is of type 'PoseControl' » et aucun Vive Tracker n'est cree (arme non trackee).
// Meme alias que les profils officiels (HTCViveControllerProfile...).
#if USE_INPUT_SYSTEM_POSE_CONTROL
using PoseControl = UnityEngine.InputSystem.XR.PoseControl;
#else
using PoseControl = UnityEngine.XR.OpenXR.Input.PoseControl;
#endif
#endif
using UnityEngine.Scripting;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace UnityEngine.XR.OpenXR.Features.Interactions
{
#if UNITY_EDITOR
    [UnityEditor.XR.OpenXR.Features.OpenXRFeature(UiName = "Vive Tracker Profile",
        BuildTargetGroups = new[] { BuildTargetGroup.Standalone},
        Company = "HTC",
        Desc = "Allows for mapping input to HTC Vive Tracker.",
        DocumentationLink = "https://www.khronos.org/registry/OpenXR/specs/1.0/html/xrspec.html#XR_HTCX_vive_tracker_interaction",
        OpenxrExtensionStrings = extensionString,
        Version = "0.0.1",
        Category = UnityEditor.XR.OpenXR.Features.FeatureCategory.Interaction,
        FeatureId = featureId)]
#endif
    public class ViveTrackerProfile : OpenXRInteractionFeature
    {
        public const string featureId = "com.unity.openxr.feature.input.vivetrackerprofile";
        
#if ENABLE_INPUT_SYSTEM
    [Preserve, InputControlLayout(displayName = "Vive Tracker")]
    public class ViveTracker : TrackedDevice
    {
        [Preserve, InputControl(offset = 0, aliases = new[] { "device", "gripPose" })]
        public PoseControl devicePose { get; private set; }
        
        [Preserve]
        // [Preserve, InputControl(offset = 53)]
        new public ButtonControl isTracked { get; private set; }
        
        [Preserve]
        // [Preserve, InputControl(offset = 56)]
        new public IntegerControl trackingState { get; private set; }
        
        [Preserve, InputControl(offset = 60, aliases = new[] { "gripPosition" })]
        new public Vector3Control devicePosition { get; private set; }
        
        [Preserve, InputControl(offset = 72, aliases = new[] { "gripOrientation" })]
        new public QuaternionControl deviceRotation { get; private set; }
        
        protected override void FinishSetup()
        {
            base.FinishSetup();
            devicePose = GetChildControl<PoseControl>("devicePose");
            isTracked = GetChildControl<ButtonControl>("isTracked");
            trackingState = GetChildControl<IntegerControl>("trackingState");
            devicePosition = GetChildControl<Vector3Control>("devicePosition");
            deviceRotation = GetChildControl<QuaternionControl>("deviceRotation");
        }
    }
#endif

        public const string profile = "/interaction_profiles/htc/vive_tracker_htcx";
        
        public const string gripPose = "/input/grip/pose";

        private const string kDeviceLocalizedName = "VIVE Tracker";
        
        public const string extensionString = "XR_HTCX_vive_tracker_interaction";

        protected override bool OnInstanceCreate(ulong instance)
        {
            if (!OpenXRRuntime.IsExtensionEnabled(extensionString))
            {
                VaroniaLog.Log($"{extensionString} not supported!");
                return false;
            }
            
            return base.OnInstanceCreate(instance);
        }
        
        protected override void RegisterDeviceLayout()
        {
#if ENABLE_INPUT_SYSTEM
            InputSystem.InputSystem.RegisterLayout(typeof(ViveTracker),
                        matches: new InputDeviceMatcher()
                        .WithInterface(XRUtilities.InterfaceMatchAnyVersion)
                        // Each action map is named "VIVE Tracker <role>" (see RegisterActionMapsWithRuntime).
                        // A plain-letters pattern is compared exactly by the Input System, so it would
                        // match none of them: the leading "^" makes it a prefix regex.
                        .WithProduct("^" + kDeviceLocalizedName));
#endif
        }
        
        protected override void UnregisterDeviceLayout()
        {
#if ENABLE_INPUT_SYSTEM
            InputSystem.InputSystem.RemoveLayout(typeof(ViveTracker).Name);
#endif
        }
        
        protected override void RegisterActionMapsWithRuntime()
        {
            uint revision = OpenXRRuntime.GetExtensionVersion(extensionString);
            foreach (VaroniaBackOffice.ItemTracking.ViveTrackerRole role in
                     System.Enum.GetValues(typeof(VaroniaBackOffice.ItemTracking.ViveTrackerRole)))
            {
                string rolePath = VaroniaBackOffice.ItemTracking.RoleToString(role);
                if (string.IsNullOrEmpty(rolePath)) continue; // First is a selection mode, not an OpenXR path.
                if ((int)role >= 13 && revision < 3) continue; // Wrists/ankles require extension revision 3.

                // A distinct product label per endpoint makes its role available to the selector.
                AddActionMap(new ActionMapConfig
                {
                    name = "vivetracker_" + rolePath,
                    localizedName = kDeviceLocalizedName + " " + rolePath,
                    desiredInteractionProfile = profile,
                    manufacturer = "HTC",
                    serialNumber = "",
                    deviceInfos = new List<DeviceConfig>
                    {
                        new DeviceConfig
                        {
                            characteristics = InputDeviceCharacteristics.TrackedDevice,
                            userPath = "/user/vive_tracker_htcx/role/" + rolePath
                        }
                    },
                    actions = new List<ActionConfig>
                    {
                        new ActionConfig
                        {
                            name = "devicePose",
                            localizedName = "Device Pose",
                            type = ActionType.Pose,
                            usages = new List<string> { "Device" },
                            bindings = new List<ActionBinding>
                            {
                                new ActionBinding { interactionPath = gripPose, interactionProfileName = profile }
                            }
                        }
                    }
                });
            }
        }
    }
}

#endif