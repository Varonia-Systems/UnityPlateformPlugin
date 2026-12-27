using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using VaroniaBackOffice;

namespace VBO_Ultimate.Runtime.Scripts.Input
{
    // A single, invisible device. No Resources asset or model per profile.
    public sealed class CustomMQTTWeapon : _Weapon
    {
        int slot;
        string key, mac, path;
        CustomDeviceState state;
        MQTTVaronia bus;
        float lastMessage, nextCheck;
        DateTime stamp;
        bool listening, suppressed;
        Action<VaroniaButton, bool> button;

        internal void Bind(int index, WeaponBinding binding, CustomDeviceState initial, ItemTracking follower)
        {
            slot = index;
            mac = binding.Identifier;
            key = binding.CustomProfile;
            path = CustomWeaponProfile.FilePath(key);
            stamp = File.GetLastWriteTimeUtc(path);
            button = (b, pressed) => VaroniaInput.SetButton(slot, b, pressed);
            trackingOpenVR = follower;
            WeaponInfo = ScriptableObject.CreateInstance<_WeaponInfo>();
            WeaponInfo.ModelId = (int)Controller.Custom;
            WeaponInfo.inputType = InputType.Mqtt;
            Apply(initial);
        }

        static Vector3 XYZ(float[] v) => new Vector3(v[0], v[1], v[2]);

        void ApplyOffsets(CustomWeaponProfile profile)
        {
            bool xr = trackingOpenVR.backend == ItemTracking.TrackingBackend.OpenXR;
            WeaponInfo.postionOffset = XYZ(xr ? profile.openXRPositionOffset ?? profile.positionOffset : profile.positionOffset);
            WeaponInfo.rotationOffset = XYZ(xr ? profile.openXRRotationOffset ?? profile.rotationOffset : profile.rotationOffset);
            WeaponInfo.DisplayNameModel = profile.name;
            trackingOpenVR.positionOffset = WeaponInfo.postionOffset;
            trackingOpenVR.rotationOffset = WeaponInfo.rotationOffset;
        }

        void Apply(CustomDeviceState next)
        {
            ApplyOffsets(next.Profile);
            state = next;
            state.Publish = Publish;
            VaroniaInput.Custom[slot] = state;
            Status();
        }

        void OnEnable()
        {
            if (state == null) return;
            VaroniaInput.Custom[slot] = state;
            Attach();
        }

        void Attach()
        {
            if (listening || BackOfficeVaronia.Instance == null) return;
            bus = BackOfficeVaronia.Instance.mqttClient;
            if (bus == null) return;
            bus.ReceiveMsg += Receive;
            bus.ConnectionSucceeded += Subscribe;
            listening = true;
            Subscribe();
        }

        bool Connected => bus != null && bus.client != null && bus.client.IsConnected;

        void Subscribe()
        {
            if (!Connected) return;
            try { bus.client.Subscribe(new[] {state.Receive + "#"}, new byte[] {0}); }
            catch (Exception e) { Debug.LogWarning("[Custom] " + e.Message); }
        }

        bool Publish(string topic, string value)
        {
            if (!Connected) return false;
            try
            {
                bus.client.Publish(topic, Encoding.UTF8.GetBytes(value), 0, false);
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[Custom] " + e.Message); return false; }
        }

        void Status() => VaroniaInput.SetDeviceData(slot, IsConnected, (int)BatteryLevel,
            (float)RSSI, (int)BOOT_Time, WeaponInfo.DisplayNameModel);

        void Receive(string topic, byte[] bytes)
        {
            if (!topic.StartsWith(state.Receive, StringComparison.Ordinal) || bytes == null || bytes.Length > 256) return;
            var raw = Encoding.UTF8.GetString(bytes);
            var m = state.Profile.mqtt;
            bool telemetry = false;
            if (topic == state.Receive + m.battery || topic == state.Receive + m.signal || topic == state.Receive + m.uptime)
            {
                if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    || !CustomWeaponProfile.Finite(n)) return;
                if (topic == state.Receive + m.battery) BatteryLevel = Mathf.Round(100 * Mathf.InverseLerp(3.15f, 4.2f, n));
                else if (topic == state.Receive + m.signal) RSSI = n;
                else BOOT_Time = (long)(n / 1000);
                telemetry = true;
            }
            else if (DebugModeOverlay.IsDebugMode || !state.Accept(topic, raw, Time.frameCount, button)) return;
            lastMessage = Time.realtimeSinceStartup;
            if (!IsConnected || telemetry) { IsConnected = true; Status(); }
        }

        void Offline()
        {
            state.Reset(Time.frameCount, button);
            IsConnected = false;
            Status();
        }

        static string Mapping(CustomWeaponProfile profile) =>
            Newtonsoft.Json.JsonConvert.SerializeObject(new object[] {profile.mqtt, profile.inputs, profile.outputs});

        void Update()
        {
            if (state == null) return;
            Attach();
            float now = Time.realtimeSinceStartup;
            if (IsConnected && (!Connected || now - lastMessage >= 5)) Offline();
            if (DebugModeOverlay.IsDebugMode && !suppressed) state.Reset(Time.frameCount, button);
            suppressed = DebugModeOverlay.IsDebugMode;
            if (now < nextCheck) return;
            nextCheck = now + 1;
            try
            {
                var current = File.GetLastWriteTimeUtc(path);
                if (current == stamp) return;
                stamp = current;
                var next = new CustomDeviceState(CustomWeaponProfile.Load(key), mac);
                // Déplacer le tracker pendant une pression ne doit pas simuler de relâchement.
                if (Mapping(state.Profile) == Mapping(next.Profile))
                {
                    ApplyOffsets(next.Profile);
                    Status();
                    return;
                }
                var previous = state.Receive;
                Offline();
                Apply(next);
                if (state.Receive != previous) Subscribe();
            }
            catch (Exception e) { Debug.LogWarning("[Custom] Profil précédent conservé. " + e.Message); }
        }

        void OnDisable()
        {
            if (listening && bus != null)
            {
                bus.ReceiveMsg -= Receive;
                bus.ConnectionSucceeded -= Subscribe;
            }
            listening = false;
            if (state != null && VaroniaInput.Custom.TryGetValue(slot, out var active) && active == state)
            {
                Offline();
                VaroniaInput.Custom.Remove(slot);
            }
        }

        protected override void OnDestroy()
        {
            if (WeaponInfo != null) Destroy(WeaponInfo);
            base.OnDestroy();
        }
    }
}
