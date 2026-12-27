using System;
using System.Collections.Generic;

namespace VaroniaBackOffice
{
    // One instance per binding, even when two devices share the same profile.
    internal sealed class CustomDeviceState
    {
        internal sealed class Input
        {
            public CustomChannel Channel;
            public VaroniaButton? Button;
            public float Value;
            public bool Held;
            public int Down = -1, Up = -1;
        }

        readonly Dictionary<string, Input> names = new Dictionary<string, Input>();
        readonly Dictionary<string, Input> topics = new Dictionary<string, Input>();
        readonly Dictionary<string, CustomChannel> outputs = new Dictionary<string, CustomChannel>();
        internal Func<string, string, bool> Publish;
        public readonly string Receive, Send;
        public readonly CustomWeaponProfile Profile;

        public CustomDeviceState(CustomWeaponProfile profile, string mac)
        {
            if (!CustomWeaponProfile.TopicPart(mac)) throw new ArgumentException("Identifier MQTT incorrect");
            Profile = profile;
            Receive = profile.mqtt.receive.Replace("{MAC}", mac);
            Send = profile.mqtt.send.Replace("{MAC}", mac);
            foreach (var c in profile.inputs)
            {
                var i = new Input { Channel = c };
                if (!string.IsNullOrEmpty(c.legacyButton))
                    i.Button = (VaroniaButton)Enum.Parse(typeof(VaroniaButton), c.legacyButton);
                names.Add(c.name, i);
                topics.Add(Receive + c.topic, i);
            }
            foreach (var c in profile.outputs) outputs.Add(c.name, c);
        }

        public Input Find(string name) => name != null && names.TryGetValue(name, out var i) ? i : null;

        public bool Accept(string topic, string raw, int frame, Action<VaroniaButton, bool> changed)
        {
            if (!topics.TryGetValue(topic, out var i) || !i.Channel.TryRead(raw, Profile.mqtt, out float value)) return false;
            i.Value = value;
            bool pressed = value >= i.Channel.threshold;
            if (i.Held != pressed)
            {
                i.Held = pressed;
                if (pressed) i.Down = frame;
                else i.Up = frame;
                if (i.Button.HasValue) changed(i.Button.Value, pressed);
            }
            return true;
        }

        public void Reset(int frame, Action<VaroniaButton, bool> changed)
        {
            foreach (var i in names.Values)
            {
                i.Value = 0;
                if (!i.Held) continue;
                i.Held = false;
                i.Up = frame;
                if (i.Button.HasValue) changed(i.Button.Value, false);
            }
        }

        public bool Output(string name, float value, Func<string, string, bool> publish)
        {
            if (name == null || !(value >= 0 && value <= 1) || !outputs.TryGetValue(name, out var c)) return false;
            return publish(Send + c.topic, c.Encode(value, Profile.mqtt));
        }
    }

    public partial class VaroniaInput
    {
        internal static readonly Dictionary<int, CustomDeviceState> Custom = new Dictionary<int, CustomDeviceState>();

        static CustomDeviceState.Input Channel(int slot, string name) =>
            Custom.TryGetValue(slot, out var state) ? state.Find(name) : null;

        public static float GetValue(string name) => GetValue(VaroniaWeaponRegistry.DefaultIndex, name);
        public static float GetValue(int slot, string name) => Channel(slot, name)?.Value ?? 0;
        public static bool GetButton(string name) => GetButton(VaroniaWeaponRegistry.DefaultIndex, name);
        public static bool GetButton(int slot, string name) => Channel(slot, name)?.Held ?? false;
        public static bool GetButtonDown(string name) => GetButtonDown(VaroniaWeaponRegistry.DefaultIndex, name);
        public static bool GetButtonDown(int slot, string name) => Channel(slot, name)?.Down == UnityEngine.Time.frameCount;
        public static bool GetButtonUp(string name) => GetButtonUp(VaroniaWeaponRegistry.DefaultIndex, name);
        public static bool GetButtonUp(int slot, string name) => Channel(slot, name)?.Up == UnityEngine.Time.frameCount;
        public static bool SetOutput(string name, float value) => SetOutput(VaroniaWeaponRegistry.DefaultIndex, name, value);
        public static bool SetOutput(int slot, string name, float value) =>
            Custom.TryGetValue(slot, out var state) && state.Publish != null && state.Output(name, value, state.Publish);
    }
}
