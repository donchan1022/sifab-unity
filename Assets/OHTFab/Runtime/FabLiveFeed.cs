using System;
using System.Collections;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Networking;

namespace OHTFab
{
    // HTTP windows contain an initial track frame and ordered changes through a confirmed
    // simulator frontier. Playback never advances past that frontier, even when requests stop.
    internal sealed class FabLiveFeed : IDisposable
    {
        private const string TopologySha = "7f4d570ba0e8612a6e364d905e134172ad36e06d34994d1ccc55dbd497695367";
        private const double MicrosPerSecond = 1_000_000;
        private const float TestRate = 60f;
        private const float TestBufferSeconds = 5f;
        private readonly MonoBehaviour owner;
        private readonly FabLayout layout;
        private readonly string layoutSha;
        private readonly string historyId;
        private readonly Coroutine polling;
        private readonly float liveBufferSeconds;
        private UnityWebRequest inFlight;
        private Window window;
        private double lastAdvance;
        private double lastReceivedAt;
        private bool unavailable;
        private bool waitingForBuffer;

        [Serializable]
        private sealed class Window
        {
            public int version;
            public long sequence, eventsBeforeWindow;
            public string session, topologySha, layoutSha, runId, historyId, sourceMode;
            public double startUs, frontierUs, windowStartUs, horizonUs;
            public float rate, bufferLimitSeconds;
            public bool ended;
            public VehicleTrack[] tracks;
            public FabEventData eventData;
        }

        public FabReplayEngine Projection { get; private set; }
        public FabEventData Events => window?.eventData;
        public double TimeUs { get; private set; }
        public string Session => window?.session;
        public string RunId => window?.runId;
        public string HistoryId => window?.historyId;
        public string SourceMode => window?.sourceMode;
        public long Sequence => window?.sequence ?? 0;
        public double ConfirmedTimeUs => window?.frontierUs ?? 0;
        public long EventsBeforeWindow => window?.eventsBeforeWindow ?? 0;
        private bool TeamSource => !string.IsNullOrEmpty(historyId);
        public float HorizonSeconds => window != null ? (float)(window.horizonUs / MicrosPerSecond) : 0f;
        public bool Unavailable => unavailable;
        public float Rate => window?.rate ?? 1f;
        public float BufferSeconds
        {
            get
            {
                float target = Rate == TestRate ? TestBufferSeconds : liveBufferSeconds;
                return window != null && window.bufferLimitSeconds > 0f ? Mathf.Min(target, window.bufferLimitSeconds) : target;
            }
        }
        public double? DisplayDelaySeconds => window != null && !unavailable
            ? Math.Max(0, (window.frontierUs - TimeUs) / (MicrosPerSecond * Rate)) : (double?)null;
        public double? LastDataAgeSeconds => window != null && unavailable
            ? Math.Max(0, Time.realtimeSinceStartupAsDouble - lastReceivedAt) : (double?)null;

        public string Status
        {
            get
            {
                if (unavailable) return window == null ? "LIVE UNAVAILABLE" : "LIVE STALE";
                if (window == null) return "LIVE CONNECTING";
                if (window.ended) return TimeUs >= window.frontierUs ? "SIMULATION ENDED" : "LIVE FINALIZING";
                bool buffering = Rate == TestRate || TeamSource ? waitingForBuffer :
                    window.frontierUs < BufferUs || Time.realtimeSinceStartupAsDouble - lastAdvance > 1.5;
                if (buffering) return "LIVE BUFFERING";
                if (TeamSource) return window.sourceMode == "recorded" ? "KAFKA RECORDED" : "KAFKA SIMULATED LIVE";
                return "SIMULATOR LIVE";
            }
        }

        private double BufferUs => BufferSeconds * MicrosPerSecond * Rate;
        private double DisplayTarget => window.ended ? window.frontierUs : Math.Max(window.windowStartUs, window.frontierUs - BufferUs);

        public FabLiveFeed(MonoBehaviour owner, FabLayout layout, byte[] layoutBytes, string url, float bufferSeconds,
                           string historyId = null)
        {
            this.owner = owner;
            this.layout = layout;
            this.historyId = historyId;
            liveBufferSeconds = Mathf.Clamp(bufferSeconds, 0f, 5f);
            using (var hash = SHA256.Create())
                layoutSha = BitConverter.ToString(hash.ComputeHash(layoutBytes)).Replace("-", "").ToLowerInvariant();
            polling = owner.StartCoroutine(Poll(url));
        }

        public static string DefaultUrl()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (Uri.TryCreate(Application.absoluteURL, UriKind.Absolute, out var uri))
                return uri.GetLeftPart(UriPartial.Authority) + "/oht-live";
            return "";
#else
            return "http://127.0.0.1:8788/oht-live";
#endif
        }

        public void Tick(float deltaSeconds)
        {
            if (window == null || unavailable) return;
            double nextTimeUs = TimeUs + deltaSeconds * Rate * MicrosPerSecond;
            if ((Rate == 1f && !TeamSource) || window.ended)
            {
                TimeUs = Math.Min(DisplayTarget, nextTimeUs);
                return;
            }

            // Keep the displayed instant while buffering, then resume from that instant.
            // The confirmed window bounds all movement between source updates.
            if (waitingForBuffer)
            {
                if (window.frontierUs - TimeUs < BufferUs) return;
                waitingForBuffer = false;
            }

            TimeUs = Math.Min(window.frontierUs, nextTimeUs);
            if (TimeUs >= window.frontierUs) waitingForBuffer = true;
        }

        private IEnumerator Poll(string url)
        {
            var interval = new WaitForSecondsRealtime(.25f);
            while (true)
            {
                using (var request = UnityWebRequest.Get(url))
                {
                    inFlight = request;
                    request.timeout = 4;
                    yield return request.SendWebRequest();
                    inFlight = null;
                    if (request.responseCode == 202 && window == null)
                        unavailable = false;
                    else if (request.result != UnityWebRequest.Result.Success || request.responseCode != 200)
                        MarkUnavailable("HTTP " + request.responseCode + " " + request.error);
                    else
                    {
                        try
                        {
                            if (request.downloadedBytes > (TeamSource ? 8UL : 4UL) * 1024 * 1024)
                                throw new FormatException("Simulator window exceeds the size limit.");
                            Accept(JsonUtility.FromJson<Window>(request.downloadHandler.text));
                            lastReceivedAt = Time.realtimeSinceStartupAsDouble;
                            unavailable = false;
                        }
                        catch (Exception error) { MarkUnavailable(error.Message); }
                    }
                }

                if (window != null && window.ended && !unavailable) yield break;
                yield return interval;
            }
        }

        private void MarkUnavailable(string reason)
        {
            if (!unavailable) Debug.LogWarning("[FAB LIVE] " + reason);
            unavailable = true;
            if (Rate == TestRate || TeamSource) waitingForBuffer = true;
        }

        private void Accept(Window next)
        {
            var expectedTopology = string.IsNullOrEmpty(layout.topologySha) ? TopologySha : layout.topologySha;
            if (next == null || next.version != 1 || next.topologySha != expectedTopology || next.layoutSha != layoutSha ||
                string.IsNullOrEmpty(next.runId) || next.eventData?.runId != next.runId ||
                (TeamSource ? next.historyId != historyId ||
                    (next.sourceMode != "recorded" && next.sourceMode != "simulated_live")
                    : next.runId != layout.runId || !string.IsNullOrEmpty(next.historyId)) ||
                !Guid.TryParse(next.session, out _) || (next.rate != 1f && next.rate != TestRate) ||
                !Finite(next.frontierUs) || !Finite(next.windowStartUs) || !Finite(next.horizonUs) ||
                !Finite(next.startUs) || next.startUs < 0 ||
                next.horizonUs <= 0 || next.frontierUs > next.horizonUs || next.windowStartUs < next.startUs ||
                next.frontierUs < next.windowStartUs || next.sequence <= 0 || next.eventsBeforeWindow < 0 ||
                next.tracks?.Length != layout.vehicles.Length || next.eventData.events == null ||
                next.eventData.maintenance == null || next.eventData.completionTimes == null)
                throw new FormatException("Invalid simulator window or incompatible FAB topology.");

            bool newSession = window == null || next.session != window.session;
            // A restarted team bridge must catch up to the displayed history before it replaces the window.
            bool followsWindow = window != null && (!newSession || TeamSource);
            if (followsWindow)
            {
                if (next.sequence < window.sequence || next.frontierUs < window.frontierUs ||
                    next.windowStartUs < window.windowStartUs || next.horizonUs < window.horizonUs ||
                    (!TeamSource && next.horizonUs != window.horizonUs) || next.startUs != window.startUs ||
                    next.runId != window.runId || next.sourceMode != window.sourceMode || next.rate != window.rate)
                    throw new FormatException("Simulator window moved backwards.");
                if (!newSession && next.sequence == window.sequence &&
                    next.frontierUs == window.frontierUs && next.ended == window.ended)
                    return;
            }

            ValidateEvents(next);
            for (int i = 0; i < next.tracks.Length; i++)
            {
                VehicleTrack track = next.tracks[i];
                if (track?.id != layout.vehicles[i].id || track.frames == null || track.frames.Length == 0 ||
                    track.frames[0] == null || track.frames[0].timeUs > next.windowStartUs)
                    throw new FormatException("Simulator track is missing its baseline.");

                double previousTime = 0;
                long previousSequence = -1;
                foreach (TrackFrame frame in track.frames)
                {
                    if (frame == null || !Finite(frame.timeUs) || frame.timeUs < previousTime || frame.timeUs > next.frontierUs ||
                        frame.sequence < previousSequence || (frame.sequence == previousSequence && !FabWebInterop.UsesTeamLayout) ||
                        frame.sequence > next.sequence || !IsRailOffset(frame.rail, frame.offsetUm) ||
                        string.IsNullOrEmpty(frame.status) || frame.faultCount < 0 || frame.infrastructureFaultCount < 0)
                        throw new FormatException("Invalid simulator track frame.");
                    previousTime = frame.timeUs;
                    previousSequence = frame.sequence;
                    TrackMotion motion = frame.motion;
                    if (motion?.parts == null || motion.parts.Length == 0) continue;
                    if (!Finite(motion.startUs) || !Finite(motion.endUs) || !Finite(motion.progress0) ||
                        motion.startUs < 0 || motion.endUs < motion.startUs || motion.progress0 < 0 || motion.progress0 > 1)
                        throw new FormatException("Invalid simulator segment timing.");
                    foreach (MotionPart part in motion.parts)
                        if (part == null || !IsRailOffset(part.rail, part.low) || !IsRailOffset(part.rail, part.high) ||
                            part.high < part.low || !Finite(part.seconds) || part.seconds <= 0)
                            throw new FormatException("Invalid simulator rail segment.");
                }
            }

            var replayData = new FabReplayData
            {
                runId = next.runId,
                durationSeconds = (float)(next.horizonUs / MicrosPerSecond),
                vehicleTracks = next.tracks
            };
            if (newSession)
                Projection = new FabReplayEngine(layout, replayData, next.eventData, TeamSource);
            else Projection.ReplaceLiveWindow(replayData, next.eventData);

            if (newSession || next.frontierUs > window.frontierUs)
                lastAdvance = Time.realtimeSinceStartupAsDouble;
            window = next;
            if (!followsWindow)
            {
                TimeUs = next.windowStartUs == next.startUs ? next.startUs : DisplayTarget;
                waitingForBuffer = Rate == TestRate || TeamSource;
                Debug.Log("[FAB LIVE] Connected to simulator " + next.runId + " at " + Rate + "x");
            }
            else if (TimeUs < next.windowStartUs)
            {
                TimeUs = next.windowStartUs;
                if (Rate == TestRate || TeamSource) waitingForBuffer = true;
            }
        }

        private static void ValidateEvents(Window next)
        {
            double previousTime = next.windowStartUs;
            long sequence = next.eventsBeforeWindow;
            foreach (FabEvent record in next.eventData.events)
            {
                if (record == null || record.sequence != ++sequence || !Finite(record.timeUs) ||
                    record.timeUs < previousTime || record.timeUs > next.frontierUs || string.IsNullOrEmpty(record.type))
                    throw new FormatException("Unordered or incomplete simulator event window.");
                previousTime = record.timeUs;
            }
            if (sequence != next.sequence) throw new FormatException("Simulator event frontier disagrees with the window.");

            previousTime = 0;
            foreach (MaintenanceRecord record in next.eventData.maintenance)
            {
                if (record == null || string.IsNullOrEmpty(record.id) || !Finite(record.timeUs) ||
                    record.timeUs < previousTime || record.timeUs > next.frontierUs ||
                    (record.type != "maintenance_pending" && record.type != "maintenance_started" &&
                     record.type != "maintenance_recovered"))
                    throw new FormatException("Invalid simulator maintenance history.");
                previousTime = record.timeUs;
            }

            previousTime = 0;
            foreach (double time in next.eventData.completionTimes)
            {
                if (!Finite(time) || time < previousTime || time > next.frontierUs)
                    throw new FormatException("Invalid simulator delivery history.");
                previousTime = time;
            }
        }

        private bool IsRailOffset(int rail, double offset) =>
            rail >= 0 && rail < layout.rails.Length && Finite(offset) &&
            offset >= -1e-6 && offset <= layout.rails[rail].lengthUm + 1;

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        public void Dispose()
        {
            var request = inFlight;
            inFlight = null;
            request?.Abort();
            owner.StopCoroutine(polling);
            request?.Dispose();
        }
    }
}
