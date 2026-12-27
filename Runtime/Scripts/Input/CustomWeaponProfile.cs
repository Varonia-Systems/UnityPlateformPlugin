using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Scripting;

namespace VaroniaBackOffice
{
    [Preserve, Serializable]
    public sealed class CustomChannel
    {
        [Preserve] public string name, topic, legacyButton;
        [Preserve] public string type = "float";
        [Preserve] public float min, max = 1, threshold = 0.5f;

        public bool TryRead(string payload, CustomMqtt mqtt, out float value)
        {
            value = 0;
            if (type == "bool")
            {
                if (payload == mqtt.pressed) value = 1;
                return value > 0 || payload == mqtt.released;
            }
            if (!float.TryParse(payload, NumberStyles.Float, CultureInfo.InvariantCulture, out var raw)
                || !CustomWeaponProfile.Finite(raw)) return false;
            value = Math.Max(0, Math.Min(1, (raw - min) / (max - min)));
            return true;
        }

        public string Encode(float value, CustomMqtt mqtt) => type == "bool"
            ? (value >= threshold ? mqtt.pressed : mqtt.released)
            : value.ToString("R", CultureInfo.InvariantCulture);
    }

    [Preserve, Serializable]
    public sealed class CustomMqtt
    {
        [Preserve] public string receive = "DeviceToUnity/{MAC}/", send = "UnityToDevice/{MAC}/";
        [Preserve] public string pressed = "1", released = "0", battery = "BAT", signal = "RSSI", uptime = "BOOT_TIME";
    }

    [Preserve, Serializable]
    public sealed class CustomWeaponProfile
    {
        [Preserve] public int version = 1;
        [Preserve] public string id, name, image;
        [Preserve] public float[] positionOffset, rotationOffset, openXRPositionOffset, openXRRotationOffset;
        [Preserve] public CustomMqtt mqtt = new CustomMqtt();
        [Preserve] public CustomChannel[] inputs = new CustomChannel[0], outputs = new CustomChannel[0];

        public static string Root
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return "/storage/emulated/0/Varonia/CustomWeapons";
#else
                return Path.Combine(Application.persistentDataPath.Replace(
                    Application.companyName + "/" + Application.productName, "Varonia"), "CustomWeapons");
#endif
            }
        }

        public static bool ValidId(string s) => s != null && Regex.IsMatch(s, @"\A[A-Za-z0-9_-]{1,64}\z")
            && !Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);
        public static string FilePath(string key)
        {
            Require(ValidId(key), "CustomProfile manquant ou invalide");
            return Path.Combine(Root, key, "weapon.json");
        }

        public static CustomWeaponProfile Load(string key)
        {
            string path = FilePath(key);
            if (new FileInfo(path).Length > 524288) throw new InvalidDataException("Profil trop volumineux");
            return Parse(File.ReadAllText(path), key);
        }

        internal static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);
        public static bool TopicPart(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 128 &&
            !Regex.IsMatch(s, @"[/+#{}\x00-\x1f]");
        static bool Prefix(string s) => s != null && Regex.IsMatch(s, @"\A[A-Za-z0-9_-]+/\{MAC\}/\z")
            && !s.StartsWith("ServerToUnity", StringComparison.Ordinal) && !s.StartsWith("UnityToServer", StringComparison.Ordinal);
        static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidDataException(error);
        }

        public static CustomWeaponProfile Parse(string json, string key)
        {
            var p = JsonConvert.DeserializeObject<CustomWeaponProfile>(json, new JsonSerializerSettings {
                TypeNameHandling = TypeNameHandling.None, MaxDepth = 16, MetadataPropertyHandling = MetadataPropertyHandling.Ignore
            });
            Require(p != null && ValidId(key) && p.id == key && p.version == 1 && !string.IsNullOrWhiteSpace(p.name),
                "Vérifier id, name et version du profil " + key);
            Require(string.IsNullOrEmpty(p.image) || p.image == "illustration.png", "Illustration attendue au format illustration.png");
            foreach (var xyz in new[] {p.positionOffset, p.rotationOffset, p.openXRPositionOffset ?? p.positionOffset,
                p.openXRRotationOffset ?? p.rotationOffset})
                Require(xyz != null && xyz.Length == 3 && Array.TrueForAll(xyz, Finite), "Offset XYZ incorrect");
            var m = p.mqtt;
            Require(m != null && Prefix(m.receive) && Prefix(m.send) && m.send != m.receive &&
                !string.IsNullOrEmpty(m.pressed) && !string.IsNullOrEmpty(m.released) && m.pressed != m.released, "MQTT incorrect");
            var buttons = new HashSet<string>();
            foreach (bool input in new[] {true, false})
            {
                var channels = input ? p.inputs : p.outputs;
                var names = new HashSet<string>();
                var topics = new HashSet<string>();
                if (input)
                    foreach (var topic in new[] {m.battery, m.signal, m.uptime})
                        Require(TopicPart(topic) && topics.Add(topic), "Télémétrie MQTT incorrecte");
                Require(channels != null, "Liste de canaux absente");
                foreach (var c in channels)
                {
                    Require(c != null && TopicPart(c.name) && names.Add(c.name) && TopicPart(c.topic) && topics.Add(c.topic)
                        && (c.type == "float" || c.type == "bool") && c.max > c.min && Finite(c.max - c.min)
                        && c.threshold > 0 && c.threshold <= 1, "Canal invalide ou dupliqué dans " + key);
                    if (!string.IsNullOrEmpty(c.legacyButton))
                        Require(input && Enum.IsDefined(typeof(VaroniaButton), c.legacyButton) && buttons.Add(c.legacyButton),
                            "Bouton classique invalide ou déjà attribué");
                }
            }
            return p;
        }
    }
}
