using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;

namespace OHTFab
{
    internal static class FabWebInterop
    {
        public static bool Embedded
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return Parameter("embed") == "1";
#else
                return false;
#endif
            }
        }

        public static string HistoryId => Embedded ? Parameter("history_id") : null;
        public static bool UsesTeamLayout => Embedded && Parameter("layout") == "team";
        public static bool UsesHostModeSelector => UsesTeamLayout || (Embedded && Parameter("layout") == "bundled");
        public static string LayoutUrl => new Uri(new Uri(Application.absoluteURL),
            "/api/oht-3d/v1/layout?history_id=" + Uri.EscapeDataString(HistoryId ?? "")).AbsoluteUri;

        public static string LiveUrl
        {
            get
            {
                if (string.IsNullOrEmpty(HistoryId)) return null;
                var page = new Uri(Application.absoluteURL);
                return page.GetLeftPart(UriPartial.Authority) + "/api/oht-3d/v1/live?history_id=" +
                       Uri.EscapeDataString(HistoryId);
            }
        }

        private static string Parameter(string key)
        {
            if (!Uri.TryCreate(Application.absoluteURL, UriKind.Absolute, out var url)) return null;
            foreach (string part in url.Query.TrimStart('?').Split('&'))
            {
                int equals = part.IndexOf('=');
                if (equals > 0 && part.Substring(0, equals) == key)
                    return Uri.UnescapeDataString(part.Substring(equals + 1));
            }
            return null;
        }

        [Serializable]
        internal sealed class Command
        {
            public string action, id;
            public double timeUs;
        }

        [Serializable]
        internal sealed class State
        {
            public string historyId, runId, source, simulationTimeUs, status, selectedId, selectedKind;
            public string selectedStatus, eventId, eventType, confirmedSequence, focusError;
            public int observedVehicles, movingVehicles;
            public string confirmedTimeUs, displayDelayWallSeconds;
        }

        internal static string Microseconds(double value) =>
            Math.Floor(value).ToString("0", CultureInfo.InvariantCulture);

        internal static string WallSeconds(double? value) =>
            value?.ToString("0.000", CultureInfo.InvariantCulture);

        internal static void Publish(State state)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            EmitState(JsonUtility.ToJson(state));
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal", EntryPoint = "FabWebEmitState")]
        private static extern void EmitState(string json);
#endif
    }
}
