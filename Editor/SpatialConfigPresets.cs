// ============================================================================
// SpatialConfigPresets.cs
// Bibliothèque de spatials préenregistrés pour la fenêtre SpatialConfig.
//
// Modèle :
//   • Chaque spatial enregistré = un fichier .json dans …/Varonia/Spatials/.
//   • Le spatial ACTIF reste …/Varonia/NewSpatial.json (lu par le runtime
//     VaroniaSpatialLoader et par l'overlay de scène) — rien ne change côté jeu.
//   • Un pointeur ".active" dans Spatials/ mémorise le nom du spatial actif.
//
// Switch = activation immédiate : choisir un spatial dans le menu le copie
// aussitôt dans NewSpatial.json et le charge dans l'éditeur. Les modifications
// non sauvegardées déclenchent une confirmation avant de changer.
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace VaroniaBackOffice
{
    public partial class SpatialConfigReflectionEditor
    {
        // ─── State ────────────────────────────────────────────────────────────────

        /// <summary>Fichier réellement chargé dans l'éditeur (preset actif, sinon NewSpatial.json).</summary>
        private string _loadPath;

        /// <summary>Nom du spatial actif (sans extension), ou null si la bibliothèque est vide.</summary>
        private string _activePreset;

        private string[] _presetNames = Array.Empty<string>();
        private int      _presetIndex;

        private enum PresetAction { None, New, Duplicate, Rename }
        private PresetAction _pendingAction = PresetAction.None;
        private string       _pendingName   = "";

        private const string ActivePointerFile = ".active";
        private const string DefaultPresetName = "Default";

        // ─── Chemins ──────────────────────────────────────────────────────────────

        /// <summary>Dossier de la bibliothèque : …/Varonia/Spatials/.</summary>
        internal static string SpatialsDir
        {
            get
            {
                string dir = Path.GetDirectoryName(SpatialBoundarySceneOverlay.ConfigPath);
                return string.IsNullOrEmpty(dir) ? "Spatials" : Path.Combine(dir, "Spatials");
            }
        }

        private static string PresetPath(string name) => Path.Combine(SpatialsDir, name + ".json");

        private string ActivePresetPath =>
            string.IsNullOrEmpty(_activePreset) ? null : PresetPath(_activePreset);

        // ─── Bibliothèque ───────────────────────────────────────────────────────────

        private static string[] ListPresetNames()
        {
            try
            {
                if (!Directory.Exists(SpatialsDir)) return Array.Empty<string>();
                var files = Directory.GetFiles(SpatialsDir, "*.json");
                var names = new List<string>(files.Length);
                foreach (var f in files) names.Add(Path.GetFileNameWithoutExtension(f));
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        /// <summary>
        /// Crée le dossier Spatials/ si besoin, et au tout premier lancement importe
        /// le NewSpatial.json existant comme preset « Default » (ou en crée un vide),
        /// puis le marque actif.
        /// </summary>
        private void EnsureLibrary(Type configType)
        {
            try
            {
                if (!Directory.Exists(SpatialsDir)) Directory.CreateDirectory(SpatialsDir);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Création dossier Spatials échouée : {e.Message}");
                return;
            }

            if (ListPresetNames().Length > 0) return; // bibliothèque déjà peuplée

            string defaultPath = PresetPath(DefaultPresetName);
            try
            {
                if (File.Exists(_savePath))
                {
                    // Migration : le spatial déjà en place devient le preset par défaut.
                    File.Copy(_savePath, defaultPath, true);
                }
                else
                {
                    // Projet vierge : preset vide + fichier actif cohérent.
                    string empty = JObject.FromObject(Activator.CreateInstance(configType))
                        .ToString(Formatting.Indented);
                    File.WriteAllText(defaultPath, empty);
                    File.WriteAllText(_savePath, empty);
                }
                WriteActivePointer(DefaultPresetName);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Initialisation bibliothèque échouée : {e.Message}");
            }
        }

        private void ResolveActivePreset()
        {
            _presetNames = ListPresetNames();

            string active = ReadActivePointer();
            if (string.IsNullOrEmpty(active) || Array.IndexOf(_presetNames, active) < 0)
                active = _presetNames.Length > 0 ? _presetNames[0] : null;

            _activePreset = active;
            _presetIndex  = Math.Max(0, Array.IndexOf(_presetNames, active));
        }

        private static string ReadActivePointer()
        {
            try
            {
                string p = Path.Combine(SpatialsDir, ActivePointerFile);
                if (File.Exists(p)) return File.ReadAllText(p).Trim();
            }
            catch { }
            return null;
        }

        private static void WriteActivePointer(string name)
        {
            try
            {
                if (!Directory.Exists(SpatialsDir)) Directory.CreateDirectory(SpatialsDir);
                File.WriteAllText(Path.Combine(SpatialsDir, ActivePointerFile), name ?? "");
            }
            catch { }
        }

        private void SetActivePreset(string name)
        {
            _activePreset = name;
            WriteActivePointer(name);
        }

        // ─── Opérations ─────────────────────────────────────────────────────────────

        /// <summary>Active immédiatement un spatial : copie son JSON dans NewSpatial.json et le recharge.</summary>
        private void SwitchToPreset(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (name == _activePreset && !_isDirty) return;

            if (_isDirty)
            {
                int choice = EditorUtility.DisplayDialogComplex(
                    "Modifications non sauvegardées",
                    $"Le spatial courant a des modifications non enregistrées.\n" +
                    $"Que faire avant de passer à « {name} » ?",
                    "Enregistrer puis changer", "Annuler", "Abandonner les modifs");

                if (choice == 1) return;            // Annuler
                if (choice == 0) SaveToJson();      // Enregistrer (preset actif + fichier actif)
                // choice == 2 : on abandonne les modifs
            }

            string path = PresetPath(name);
            if (!File.Exists(path))
            {
                Debug.LogError($"[SpatialConfig Editor] Spatial introuvable : {path}");
                return;
            }

            try
            {
                File.Copy(path, _savePath, true); // devient le spatial actif
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Activation échouée : {e.Message}");
                return;
            }

            _isDirty = false;
            SetActivePreset(name);
            Refresh();   // recharge depuis le preset désormais actif
            Debug.Log($"[SpatialConfig Editor] Spatial actif → {name}");
        }

        private void CreateNewPreset(string name)
        {
            name = Sanitize(name);
            if (string.IsNullOrEmpty(name)) return;

            string path = PresetPath(name);
            if (File.Exists(path))
            {
                EditorUtility.DisplayDialog("Nom déjà utilisé",
                    $"Un spatial nommé « {name} » existe déjà.", "OK");
                return;
            }

            try
            {
                string empty = JObject.FromObject(Activator.CreateInstance(_configObj.GetType()))
                    .ToString(Formatting.Indented);
                File.WriteAllText(path, empty);
                File.Copy(path, _savePath, true);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Création échouée : {e.Message}");
                return;
            }

            _isDirty = false;
            SetActivePreset(name);
            Refresh();
        }

        /// <summary>Duplique l'état courant de l'éditeur (modifs non sauvegardées incluses) sous un nouveau nom, puis l'active.</summary>
        private void DuplicatePreset(string newName)
        {
            newName = Sanitize(newName);
            if (string.IsNullOrEmpty(newName) || _configObj == null) return;

            string dst = PresetPath(newName);
            if (File.Exists(dst))
            {
                EditorUtility.DisplayDialog("Nom déjà utilisé",
                    $"Un spatial nommé « {newName} » existe déjà.", "OK");
                return;
            }

            try
            {
                var jObj = JObject.FromObject(_configObj);
                foreach (var kvp in _extraFields) jObj[kvp.Key] = kvp.Value;
                string outStr = jObj.ToString(Formatting.Indented);
                File.WriteAllText(dst, outStr);
                File.WriteAllText(_savePath, outStr);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Duplication échouée : {e.Message}");
                return;
            }

            _isDirty = false;
            SetActivePreset(newName);
            Refresh();
        }

        private void RenamePreset(string oldName, string newName)
        {
            newName = Sanitize(newName);
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || newName == oldName) return;

            string src = PresetPath(oldName);
            string dst = PresetPath(newName);
            if (!File.Exists(src)) return;
            if (File.Exists(dst))
            {
                EditorUtility.DisplayDialog("Nom déjà utilisé",
                    $"Un spatial nommé « {newName} » existe déjà.", "OK");
                return;
            }

            try
            {
                File.Move(src, dst);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Renommage échoué : {e.Message}");
                return;
            }

            if (_activePreset == oldName) SetActivePreset(newName); // contenu actif inchangé
            ResolveActivePreset();
        }

        private void DeletePreset(string name)
        {
            if (string.IsNullOrEmpty(name)) return;

            bool ok = EditorUtility.DisplayDialog(
                "Supprimer le spatial",
                $"Supprimer définitivement « {name} » ?\nCette action est irréversible.",
                "Supprimer", "Annuler");
            if (!ok) return;

            try
            {
                string path = PresetPath(name);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpatialConfig Editor] Suppression échouée : {e.Message}");
                return;
            }

            if (_activePreset == name)
            {
                _isDirty = false; // les modifs portaient sur le preset supprimé
                var remaining = ListPresetNames();
                if (remaining.Length > 0)
                {
                    SwitchToPreset(remaining[0]); // bascule sur un autre spatial
                }
                else
                {
                    _activePreset = null;
                    WriteActivePointer("");
                    ResolveActivePreset();
                }
            }
            else
            {
                ResolveActivePreset();
            }
        }

        private static string Sanitize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            name = name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private void ConfirmPendingAction()
        {
            PresetAction action = _pendingAction;
            string       name   = _pendingName;
            _pendingAction = PresetAction.None;
            _pendingName   = "";

            switch (action)
            {
                case PresetAction.New:       CreateNewPreset(name);              break;
                case PresetAction.Duplicate: DuplicatePreset(name);              break;
                case PresetAction.Rename:    RenamePreset(_activePreset, name);  break;
            }
        }

        // ─── UI ───────────────────────────────────────────────────────────────────

        private void DrawPresetBar()
        {
            DrawCard(() =>
            {
                DrawSectionLabel("SPATIAL ACTIF");
                EditorGUILayout.Space(4);
                DrawDivider();
                EditorGUILayout.Space(6);

                EditorGUILayout.BeginHorizontal();

                if (_presetNames.Length == 0)
                {
                    GUILayout.Label("Aucun spatial enregistré", infoLabelStyle);
                }
                else
                {
                    EditorGUI.BeginChangeCheck();
                    int idx = EditorGUILayout.Popup(_presetIndex, _presetNames, GUILayout.Height(22));
                    if (EditorGUI.EndChangeCheck() && idx != _presetIndex && idx >= 0 && idx < _presetNames.Length)
                    {
                        SwitchToPreset(_presetNames[idx]);
                        GUIUtility.ExitGUI(); // le layout a changé après Refresh()
                    }
                }

                GUILayout.FlexibleSpace();

                if (DrawSmallButton("+ Nouveau"))
                {
                    _pendingAction = PresetAction.New;
                    _pendingName   = "";
                    FocusNameField();
                }
                if (DrawSmallButton("Dupliquer"))
                {
                    _pendingAction = PresetAction.Duplicate;
                    _pendingName   = string.IsNullOrEmpty(_activePreset) ? "Spatial" : _activePreset + " copie";
                    FocusNameField();
                }

                GUI.enabled = !string.IsNullOrEmpty(_activePreset);
                if (DrawSmallButton("Renommer"))
                {
                    _pendingAction = PresetAction.Rename;
                    _pendingName   = _activePreset ?? "";
                    FocusNameField();
                }
                if (DrawSmallButton("Supprimer"))
                {
                    DeletePreset(_activePreset);
                    GUIUtility.ExitGUI();
                }
                GUI.enabled = true;

                EditorGUILayout.EndHorizontal();

                if (_pendingAction != PresetAction.None)
                {
                    EditorGUILayout.Space(6);
                    EditorGUILayout.BeginHorizontal();

                    string lbl = _pendingAction == PresetAction.New       ? "Nouveau nom"
                               : _pendingAction == PresetAction.Duplicate ? "Copier vers"
                               :                                            "Renommer en";
                    GUILayout.Label(lbl, fieldLabelStyle, GUILayout.Width(90));

                    GUI.SetNextControlName("PresetNameField");
                    _pendingName = EditorGUILayout.TextField(_pendingName);

                    // Entrée = valider.
                    bool enterPressed = Event.current.type == EventType.KeyDown
                                        && (Event.current.keyCode == KeyCode.Return
                                            || Event.current.keyCode == KeyCode.KeypadEnter)
                                        && GUI.GetNameOfFocusedControl() == "PresetNameField";

                    if (DrawSmallButton("Valider") || enterPressed)
                    {
                        ConfirmPendingAction();
                        GUIUtility.ExitGUI();
                    }
                    if (DrawSmallButton("Annuler"))
                    {
                        _pendingAction = PresetAction.None;
                        _pendingName   = "";
                    }

                    EditorGUILayout.EndHorizontal();
                }
            }, colAccent);

            EditorGUILayout.Space(8);
        }

        private bool DrawSmallButton(string label)
        {
            var st = new GUIStyle(buttonStyle)
            {
                fontSize = 10,
                padding  = new RectOffset(10, 10, 5, 5),
                margin   = new RectOffset(2, 2, 0, 0),
            };
            return GUILayout.Button(label, st, GUILayout.Height(22));
        }

        private void FocusNameField()
        {
            EditorApplication.delayCall += () =>
            {
                EditorGUI.FocusTextInControl("PresetNameField");
                Repaint();
            };
        }
    }
}
