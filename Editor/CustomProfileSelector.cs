using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace VaroniaBackOffice
{
    public partial class GlobalConfigReflectionEditor
    {
        string[] profileKeys;
        readonly Dictionary<string, Texture2D> previews = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, string> problems = new Dictionary<string, string>();

        void OnDisable() => ClearPreviewCache();

        void ClearPreviewCache()
        {
            foreach (var t in previews.Values) if (t != null) DestroyImmediate(t);
            previews.Clear();
            problems.Clear();
            profileKeys = null;
        }

        void DrawCustomProfile(WeaponBinding entry)
        {
            string root = CustomWeaponProfile.Root;
            if (profileKeys == null)
            {
                var keys = new List<string> { "— Choisir un profil —" };
                try
                {
                    if (Directory.Exists(root))
                        keys.AddRange(Directory.GetDirectories(root).Select(Path.GetFileName)
                            .Where(CustomWeaponProfile.ValidId).OrderBy(k => k));
                }
                catch (Exception e) { Debug.LogWarning(e.Message); }
                profileKeys = keys.ToArray();
            }

            EditorGUILayout.BeginHorizontal();
            var index = Array.IndexOf(profileKeys, entry.CustomProfile);
            int next = EditorGUILayout.Popup("Profil Custom", Math.Max(0, index), profileKeys);
            if (next != Math.Max(0, index))
            {
                entry.CustomProfile = next == 0 ? null : profileKeys[next];
                _isDirty = true;
            }
            if (GUILayout.Button("Actualiser", GUILayout.Width(90))) ClearPreviewCache();
            if (GUILayout.Button("Dossier", GUILayout.Width(84)))
            {
                Directory.CreateDirectory(root);
                EditorUtility.RevealInFinder(root);
            }
            EditorGUILayout.EndHorizontal();

            var id = entry.CustomProfile;
            if (string.IsNullOrEmpty(id))
            {
                EditorGUILayout.HelpBox("Choisir un profil dans " + root, MessageType.Warning);
                return;
            }
            if (!previews.ContainsKey(id))
            {
                previews[id] = null;
                try
                {
                    var p = CustomWeaponProfile.Load(id);
                    if (!string.IsNullOrEmpty(p.image))
                    {
                        var file = new FileInfo(Path.Combine(root, id, p.image));
                        if (file.Length > 2097152) throw new InvalidDataException("Illustration limitée à 2 Mo.");
                        var data = File.ReadAllBytes(file.FullName);
                        if (data.Length < 24 || data[0] != 137 || data[1] != 80 || data[2] != 78 || data[3] != 71)
                            throw new InvalidDataException("PNG incorrect");
                        foreach (var i in new[] {16, 20})
                            if (data[i] != 0 || data[i+1] != 0 || data[i+2]*256 + data[i+3] > 4096)
                                throw new InvalidDataException("Illustration limitée à 4096 pixels par côté.");
                        var tex = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
                        if (tex.LoadImage(data, true)) previews[id] = tex;
                        else { DestroyImmediate(tex); throw new InvalidDataException("PNG incorrect"); }
                    }
                }
                catch (Exception e) { problems[id] = e.Message; }
            }
            EditorGUILayout.LabelField("CustomWeapons/" + id + "/weapon.json", EditorStyles.miniLabel);
            if (problems.TryGetValue(id, out var error)) EditorGUILayout.HelpBox(error, MessageType.Warning);
            if (previews[id] != null)
                GUI.DrawTexture(GUILayoutUtility.GetRect(100, 145, GUILayout.ExpandWidth(true)), previews[id], ScaleMode.ScaleToFit);
        }
    }
}
