using System.Collections.Generic;
using UnityEngine;

namespace VaroniaBackOffice
{
    /// <summary>
    /// Says for a few seconds, at the bottom of the PC screen, which DLCs the game loaded and why it ignored the others.
    /// Never in the headset. Nothing appears without a DLC installed. The game has nothing to do.
    /// </summary>
    sealed class VaroniaDlcToast : MonoBehaviour
    {
        const float FadeTime = 0.4f, LoadedTime = 7f, IgnoredTime = 15f;

        // Same colours as the other Varonia overlays
        static readonly Color Background = new Color(0.11f, 0.11f, 0.14f, 0.94f);
        static readonly Color Border = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color Good = new Color(0.30f, 0.85f, 0.65f, 1f);
        static readonly Color Bad = new Color(1f, 0.40f, 0.40f, 1f);
        static readonly Color Bright = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color Dim = new Color(0.62f, 0.62f, 0.69f, 1f);

        static GUIStyle nameStyle, statusStyle, reasonStyle;
        float age;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void ShowOnce()
        {
            if (VaroniaDlc.Results.Count == 0 || Application.isBatchMode) return;
            DontDestroyOnLoad(new GameObject("Varonia DLC message", typeof(VaroniaDlcToast)) { hideFlags = HideFlags.HideInHierarchy });
        }

        static float Duration(IReadOnlyList<VaroniaDlcResult> results)
        {
            foreach (var result in results)
                if (result.Refusal != null) return IgnoredTime;
            return LoadedTime;
        }

        void Update()
        {
            age += Mathf.Min(Time.unscaledDeltaTime, 0.05f); // a slow first frame must not use up the time on screen
            if (age > Duration(VaroniaDlc.Results)) Destroy(gameObject);
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            float shown = Mathf.SmoothStep(0f, 1f, Mathf.Min(age, Duration(VaroniaDlc.Results) - age) / FadeTime);
            GUI.depth = -1000;
            Draw(new Rect(0f, 0f, Screen.width, Screen.height), VaroniaDlc.Results, shown);
        }

        static void Draw(Rect screen, IReadOnlyList<VaroniaDlcResult> results, float shown)
        {
            float scale = Mathf.Max(screen.height / 1080f, 0.6f);
            SetStyles(scale);
            float y = screen.yMax - 44f * scale + (1f - shown) * 24f * scale;
            for (int i = results.Count - 1; i >= 0; i--) y = DrawOne(results[i], screen, y, scale, shown) - 10f * scale;
        }

        /// <summary>Draws one card above <paramref name="bottom"/> and returns its top.</summary>
        static float DrawOne(VaroniaDlcResult result, Rect screen, float bottom, float scale, float shown)
        {
            bool loaded = result.Refusal == null;
            Color accent = loaded ? Good : Bad;
            var name = new GUIContent("DLC " + result.Name);
            var status = new GUIContent(loaded ? VaroniaDlc.Text("CHARGÉ", "LOADED") : VaroniaDlc.Text("IGNORÉ", "IGNORED"));
            var reason = new GUIContent(result.Refusal);

            float pad = 18f * scale, line = 26f * scale, dot = 10f * scale, badgePad = 10f * scale;
            float nameWidth = nameStyle.CalcSize(name).x, badge = statusStyle.CalcSize(status).x + badgePad * 2f;
            float content = dot + pad * 0.6f + nameWidth + pad + badge;
            float reasonHeight = 0f;
            if (!loaded)
            {
                content = Mathf.Max(content, Mathf.Min(reasonStyle.CalcSize(reason).x + 2f, 560f * scale, screen.width - pad * 4f));
                reasonHeight = reasonStyle.CalcHeight(reason, content) + 6f * scale;
            }

            float width = content + pad * 2f, height = line + reasonHeight + 26f * scale, radius = 12f * scale;
            var card = new Rect(Mathf.Round(screen.center.x - width / 2f), Mathf.Round(bottom - height), Mathf.Round(width), Mathf.Round(height));
            for (int i = 4; i > 0; i--) Fill(Grow(card, i * 2f * scale), new Color(0f, 0f, 0f, 0.07f), radius + i * 2f * scale, shown); // soft shadow
            Fill(Grow(card, Mathf.Max(1f, scale)), Border, radius + 1f, shown);
            Fill(card, Background, radius, shown);

            float x = card.x + pad, middle = card.y + 13f * scale + line / 2f;
            Fill(new Rect(x - dot * 0.5f, middle - dot, dot * 2f, dot * 2f), new Color(accent.r, accent.g, accent.b, 0.18f), dot, shown);
            Fill(new Rect(x, middle - dot / 2f, dot, dot), accent, dot / 2f, shown);

            var pill = new Rect(card.xMax - pad - badge, middle - 11f * scale, badge, 22f * scale);
            Fill(pill, new Color(accent.r, accent.g, accent.b, 0.16f), 11f * scale, shown);
            Write(new Rect(x + dot + pad * 0.6f, middle - line / 2f, nameWidth + 2f, line), name, nameStyle, Bright, shown);
            Write(pill, status, statusStyle, accent, shown);
            if (!loaded) Write(new Rect(card.x + pad, card.y + 13f * scale + line + 6f * scale, content, reasonHeight), reason, reasonStyle, Dim, shown);
            return card.y;
        }

        static Rect Grow(Rect rect, float by) => new Rect(rect.x - by, rect.y - by, rect.width + by * 2f, rect.height + by * 2f);

        static void Fill(Rect rect, Color color, float radius, float shown)
        {
            color.a *= shown;
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, 0f, radius);
        }

        static void Write(Rect rect, GUIContent text, GUIStyle style, Color color, float shown)
        {
            color.a *= shown;
            style.normal.textColor = color;
            style.Draw(rect, text, false, false, false, false);
        }

        static void SetStyles(float scale)
        {
            nameStyle = nameStyle ?? new GUIStyle { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold };
            statusStyle = statusStyle ?? new GUIStyle { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            reasonStyle = reasonStyle ?? new GUIStyle { alignment = TextAnchor.UpperLeft, wordWrap = true };
            nameStyle.fontSize = Mathf.RoundToInt(19f * scale);
            statusStyle.fontSize = Mathf.RoundToInt(12f * scale);
            reasonStyle.fontSize = Mathf.RoundToInt(14f * scale);
        }
    }
}
