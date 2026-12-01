using System;
using System.Collections.Generic;
using System.Collections;
using UnityEngine.Networking;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Unity.Cinemachine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace OHTFab
{
    // Attach to ONE empty GameObject in SampleScene. Disable the old OHT_Bootstrap.
    // Full source-derived FAB is created on Play; source topology is not modified.
    public sealed partial class FabBootstrap : MonoBehaviour
    {
        [Header("Replay (recorded simulator output, NOT live)")]
        [Range(0,1800)] public float startAtSeconds=600;
        [Range(0.3f,10f)] public float hologramWaveSeconds=3.2f;
        [Range(.3f,3f)] public float cameraBlendSeconds=1.15f;
        [Header("Starting map viewpoint")]
        [Range(-180f,180f)] public float initialYaw=0f;
        [Range(25f,83f)] public float initialPitch=62f;
        [Range(.45f,1.20f)] public float initialDistanceFactor=.72f;
        [Header("ONLY mode: visual size (does not change simulator data)")]
        [Range(1.0f,2.0f)] public float faultFocusDisplayScale=1.50f;
        [Range(1.0f,3.0f)] public float ohtOnlyDisplayScale=2.40f;
        [Header("Team API status probe (read-only; does NOT make 3D live)")]
        [Tooltip("Reads the team's /status projection only. Vehicle positions remain simulator Replay.")]
        public bool enableApiStatusProbe=false;
        [Tooltip("Empty: use current website origin in Web build, or http://127.0.0.1:8000 in Editor. Use an HTTPS endpoint when deploying over HTTPS.")]
        public string operationsApiBaseUrl="";
        [Tooltip("Must match an item from GET /api/operations/v1/histories. No automatic history guessing.")]
        public string operationsHistoryId="";
        [Range(2f,30f)] public float apiPollIntervalSeconds=5f;
        [Serializable] private sealed class OperationsFreshness { public string state; public float processing_age_seconds; }
        [Serializable] private sealed class OperationsHealth { public string status; }
        [Serializable] private sealed class OperationsSnapshot
        {
            public string api_version,source_mode,history_id;
            public OperationsFreshness freshness;
            public OperationsHealth health;
        }
        [Serializable] private sealed class OperationsToolsByState
        {
            public int down,setup,loading,processing,unloading,exchanging,no_recorded_activity,unknown;
        }
        [Serializable] private sealed class OperationsToolSummary
        {
            public int count;
            public OperationsToolsByState by_state;
        }
        [Serializable] private sealed class OperationsVehicleSummary { public int count; }
        [Serializable] private sealed class OperationsFactory
        {
            public OperationsToolSummary tools;
            public OperationsVehicleSummary vehicles;
        }
        [Serializable] private sealed class OperationsOverview
        {
            public string projected_through_sequence;
            public OperationsFactory factory;
        }
        [Header("Running simulator (local bridge)")]
        [Tooltip("Empty uses localhost in Editor and /oht-live on the Web player origin.")]
        public string liveBridgeUrl = "";
        [Range(0f, 5f)] public float liveBufferSeconds = 3f;

        private FabLayout layout;
        private byte[] layoutBytes;
        private FabLiveFeed liveFeed;
        private string liveSession;
        private bool liveStartError;
        private bool embedded;
        private double nextWebStateAt;
        private bool ShowingLive => liveFeed?.Projection != null;
        private FabReplayEngine FrameEngine => liveFeed?.Projection ?? replay;
        private FabEventData FrameEvents => liveFeed?.Events ?? sourceEvents;
        private double FrameTimeUs => ShowingLive ? liveFeed.TimeUs : timeSeconds * 1e6;
        private FabReplayData data;
        private FabEventData sourceEvents;
        private FabReplayEngine replay;
        private FabSceneBuilder.SceneResult scene;
        private FabHud hud;
        private Camera mainCamera;
        private CinemachineCamera overviewCamera,focusCamera;
        private FabSelectable selected;
        private Renderer highlightedRenderer;
        private MaterialPropertyBlock vehicleAppearance;
        private MaterialPropertyBlock equipmentAppearance;
        private bool holoMode, changing, waveToHolo, playing;
        private float waveElapsed, timeSeconds, playbackSpeed=10f;
        // Head-on, moderately elevated overview. Drag/right-click can still orbit freely.
        private float overviewYaw,overviewPitch,overviewDistance;
        private float initialOverviewDistance;
        private bool overviewFromFocus;
        private float mapYaw, mapPitch;
        private static readonly Color CleanroomBackdrop = new Color(.23f, .30f, .36f);
        private Vector3 overviewTarget=Vector3.zero;
        private bool pointerStartedInMap, pointerDragging;
        private Vector2 mousePressedAt, previousPointer;
        private string selectionHint="";
        private float selectionHintUntil;
        private float focusYaw=42,focusPitch=26,focusDistance=12;
        private float lastHudUpdate;
        private readonly string[] cachedStatus=new string[200];
        private readonly int[] fleetCounts = new int[7];
        private int bayCount;
        private readonly string[] cachedTasks = new string[200];
        // Presentation-only modes. Source topology/positions are never changed.
        private bool faultFocusMode, ohtOnlyMode;
        private readonly List<FabSelectable> faultTargets=new List<FabSelectable>();
        private int faultIndex;
        // Fault visuals grow 1.50x by default; OHT proxies grow 2.40x.
        // Approximate projected footprint: ordinary tool ~3.75 x 5.85m;
        // OHT proxy ~3.84 x 5.40m. Actual on-screen size varies by distance.
        // Each active fault gets its own selectable, presentation-only floating proxy.
        private sealed class RaisedFault
        {
            public FabSelectable asset;
            public FabSelectable proxy;
            public GameObject gameObject;
            public Vector3 start,end,baseScale;
            public float animation;
        }
        private readonly Dictionary<string,RaisedFault> raisedFaults=new Dictionary<string,RaisedFault>();
        private Material ghostMaterial;
        // Frozen completed wave fronts allow mode reversal without snapping unfinished pixels.
        private struct FrozenWave {public float radius,target;}
        private readonly List<FrozenWave> frozenWaves=new List<FrozenWave>(4);
        private const int MaxFrozenWaves=4;
        private static readonly int PriorCount=Shader.PropertyToID("_OHT_PriorWaveCount");
        private static readonly int[] PriorRadius={Shader.PropertyToID("_OHT_PriorRadius0"),Shader.PropertyToID("_OHT_PriorRadius1"),Shader.PropertyToID("_OHT_PriorRadius2"),Shader.PropertyToID("_OHT_PriorRadius3")};
        private static readonly int[] PriorTarget={Shader.PropertyToID("_OHT_PriorTarget0"),Shader.PropertyToID("_OHT_PriorTarget1"),Shader.PropertyToID("_OHT_PriorTarget2"),Shader.PropertyToID("_OHT_PriorTarget3")};

        // OHT ONLY smoothly scales all visual proxies in/out, without changing source poses.
        private const float OhtScaleDuration=.55f;
        private float ohtCurrentScale=1f, ohtScaleFrom=1f, ohtScaleTarget=1f, ohtScaleElapsed;
        private bool ohtScaleAnimating;
        // OHT display size is derived from the normal proxy and the inspector multiplier.
        private readonly Dictionary<string,FabSelectable> searchable=new Dictionary<string,FabSelectable>(1300);
        private readonly Dictionary<string,int> maintenanceFlags=new Dictionary<string,int>();
        private string startupError="";
        private static readonly int HoloMode=Shader.PropertyToID("_OHT_HoloMode");
        private static readonly int WaveActive=Shader.PropertyToID("_OHT_WaveActive");
        private static readonly int WaveToHolo=Shader.PropertyToID("_OHT_WaveToHolo");
        private static readonly int WaveRadius=Shader.PropertyToID("_OHT_WaveRadius");
        private static readonly int WaveOrigin=Shader.PropertyToID("_OHT_WaveOrigin");
        private static readonly int FocusRing = Shader.PropertyToID("_FabFocus");
        private static readonly int SelectedOutline = Shader.PropertyToID("_FabSelected");

        private IEnumerator Start()
        {
            if (FabWebInterop.UsesTeamLayout)
            {
                using (var request = UnityWebRequest.Get(FabWebInterop.LayoutUrl))
                {
                    request.timeout = 15;
                    yield return request.SendWebRequest();
                    if (request.result != UnityWebRequest.Result.Success || request.responseCode != 200 ||
                        request.downloadedBytes > 16UL * 1024 * 1024)
                    {
                        startupError = "Could not load the verified team layout (HTTP " + request.responseCode + ").";
                        Debug.LogError(startupError);
                        yield break;
                    }
                    layoutBytes = request.downloadHandler.data;
                }
            }
            InitializeScene();
        }

        private void InitializeScene()
        {
            try
            {
                if (FabWebInterop.UsesTeamLayout)
                {
                    layout = JsonUtility.FromJson<FabLayout>(Encoding.UTF8.GetString(layoutBytes));
                    if (layout?.topologySha?.Length != 64 || layout.nodes == null || layout.nodes.Length < 2 || layout.rails == null ||
                        layout.vehicles == null || layout.equipment == null || layout.vehicles.Length == 0)
                        throw new FormatException("Invalid team layout.");
                    // A baseline supplies geometry. Only observed Kafka poses may make a vehicle visible.
                    var tracks = Array.ConvertAll(layout.vehicles, v => new VehicleTrack { id = v.id,
                        frames = new[] { new TrackFrame { rail = v.rail, offsetUm = v.offsetUm,
                            poseUnavailable = true, status = "unknown" } } });
                    data = new FabReplayData { runId = layout.runId, vehicleTracks = tracks };
                    sourceEvents = new FabEventData { runId = layout.runId, events = Array.Empty<FabEvent>(),
                        maintenance = Array.Empty<MaintenanceRecord>(), completionTimes = Array.Empty<double>() };
                    playing = false;
                }
                else
                {
                    var layoutAsset=Resources.Load<TextAsset>("OHTFab/fab_layout");
                    var replayText=Resources.Load<TextAsset>("OHTFab/fab_replay");
                    var eventText=Resources.Load<TextAsset>("OHTFab/fab_events");
                    if(layoutAsset==null || replayText==null || eventText==null)
                        throw new InvalidOperationException("Missing one or more Resources/OHTFab/fab_*.json files.");
                    layout=JsonUtility.FromJson<FabLayout>(layoutAsset.text);
                    data=JsonUtility.FromJson<FabReplayData>(replayText.text);
                    sourceEvents=JsonUtility.FromJson<FabEventData>(eventText.text);
                    if(layout==null||layout.rails==null||data==null||data.vehicleTracks==null||sourceEvents==null)
                        throw new InvalidOperationException("Unable to read source-derived simulator JSON.");
                    if(layout.equipment.Length!=1098 || layout.rails.Length!=3424 || layout.vehicles.Length!=200 || sourceEvents.events.Length!=2902)
                        throw new InvalidOperationException("Unexpected topology/event counts - stop rather than display mismatched data.");
                    layoutBytes = layoutAsset.bytes;
                }
                var bays = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rail in layout.rails)
                    if (!string.IsNullOrEmpty(rail.bay)) bays.Add(rail.bay);
                bayCount = bays.Count;
                replay=new FabReplayEngine(layout,data,sourceEvents);
                Shader shader=Shader.Find("OHTPrototype/RadialHologram");
                if(shader==null)throw new InvalidOperationException("RadialHologram.shader is missing. Keep the working v0.2.3.1 or v0.3 shader.");
                scene=new FabSceneBuilder(layout,shader).Build();
                vehicleAppearance = new MaterialPropertyBlock();
                equipmentAppearance = new MaterialPropertyBlock();
                Shader ghostShader=Shader.Find("OHTFab/DimmedGhost");
                if(ghostShader==null)throw new InvalidOperationException("Missing Assets/OHTFab/Shaders/FabDimmedGhost.shader. Import the complete v0.5 patch.");
                ghostMaterial=new Material(ghostShader){name="OHT focus - translucent background"};
                foreach(var e in scene.equipment)searchable[e.id]=e;
                foreach(var e in scene.vehicles)searchable[e.id]=e;
                timeSeconds=Mathf.Clamp(startAtSeconds,0,layout.durationSeconds);
                // Fill the viewport initially; the entire source topology remains available by zooming out.
                overviewYaw=initialYaw;
                overviewPitch=initialPitch;
                initialOverviewDistance=scene.overviewDistance*initialDistanceFactor;
                overviewDistance=initialOverviewDistance;
                overviewTarget=Vector3.zero;
                SetupCinemachine();
                hud=new FabHud(UserAction(ToggleMode),UserAction(ReturnOverview),UserAction(TogglePlay),
                    value=>{if(!DemoOwnsInput)Seek(value);},value=>{if(!DemoOwnsInput)SetSpeed(value);},
                    value=>{if(!DemoOwnsInput)Search(value);},UserAction(()=>Seek(500)),
                    UserAction(ToggleFaultFocus),UserAction(ToggleOhtOnly),
                    UserAction(()=>CycleOnlyTarget(-1)),UserAction(()=>CycleOnlyTarget(1)),UserAction(ToggleLive));
                embedded = FabWebInterop.Embedded;
                if (embedded) hud.SetEmbedded();
                else if(enableApiStatusProbe)StartCoroutine(PollOperationsStatus());
                if (FabWebInterop.UsesHostModeSelector) hud.UseExternalModeSelector();
                if (FabWebInterop.UsesTeamLayout) ToggleLive();
                RefreshEquipmentFaults();
                RefreshFaultTargets();
                UpdateVehicles();
                UpdateHud();
                SetShaderGlobals();
                Debug.Log($"[OHT FAB] {layout.runId} | E={layout.equipment.Length} R={layout.rails.Length} V={layout.vehicles.Length}");
            }
            catch(Exception ex)
            {
                startupError=ex.ToString();
                Debug.LogError("[OHT FAB] Startup failed: "+startupError);
                enabled=false;
            }
        }
        // Deliberately observational: the team Operations API does not publish the continuous
        // vehicle motion segments used by FabReplayEngine. Never mark the 3D pose as LIVE here.
        private IEnumerator PollOperationsStatus()
        {
            if(string.IsNullOrWhiteSpace(operationsHistoryId))
            {
                hud?.UpdateBackendProbe("HISTORY ID REQUIRED",false);
                hud?.UpdateBackendSummary("Select a history_id from the team's /histories API.");
                yield break;
            }
            string baseUrl=(operationsApiBaseUrl??"").Trim();
            if(string.IsNullOrEmpty(baseUrl))
            {
                if(Application.platform==RuntimePlatform.WebGLPlayer)
                {
                    Uri origin;
                    if(!Uri.TryCreate(Application.absoluteURL,UriKind.Absolute,out origin))
                    {
                        hud?.UpdateBackendProbe("INVALID WEB ORIGIN",false);
                        yield break;
                    }
                    baseUrl=origin.GetLeftPart(UriPartial.Authority);
                }
                else baseUrl="http://127.0.0.1:8000";
            }
            string apiRoot=baseUrl.TrimEnd('/')+"/api/operations/v1/";
            string historyQuery="?history_id="+UnityWebRequest.EscapeURL(operationsHistoryId);
            int iteration=0;
            while(enabled)
            {
                bool statusOk=false;
                using(var request=UnityWebRequest.Get(apiRoot+"status"+historyQuery))
                {
                    request.timeout=8;
                    yield return request.SendWebRequest();
                    if(request.result!=UnityWebRequest.Result.Success)
                    {
                        hud?.UpdateBackendProbe("UNAVAILABLE ("+request.responseCode+")",false);
                        hud?.UpdateBackendSummary("TEAM API unavailable. Existing 3D Replay remains usable.");
                    }
                    else
                    {
                        try
                        {
                            var result=JsonUtility.FromJson<OperationsSnapshot>(request.downloadHandler.text);
                            string fresh=result?.freshness?.state??"unknown";
                            string health=result?.health?.status??"unknown";
                            string source=result?.source_mode??"unknown";
                            statusOk=health=="ok" && (fresh=="current" || fresh=="not_applicable");
                            string badge=source=="recorded" ? "RECORDED SOURCE" :
                                (statusOk ? "STATE CURRENT" : "STATE "+fresh.ToUpperInvariant());
                            hud?.UpdateBackendProbe(badge+" · 3D REPLAY",statusOk);
                        }
                        catch(Exception)
                        {
                            hud?.UpdateBackendProbe("INVALID RESPONSE",false);
                        }
                    }
                }
                // Overview is a potentially expensive projection query. Read it only
                // once per three status polls; never issue one request per vehicle.
                if(statusOk && iteration%3==0)
                {
                    using(var request=UnityWebRequest.Get(apiRoot+"overview"+historyQuery))
                    {
                        request.timeout=10;
                        yield return request.SendWebRequest();
                        if(request.result==UnityWebRequest.Result.Success)
                        {
                            try
                            {
                                var snapshot=JsonUtility.FromJson<OperationsOverview>(request.downloadHandler.text);
                                if(snapshot?.factory?.tools!=null && snapshot.factory.vehicles!=null)
                                {
                                    int down=snapshot.factory.tools.by_state!=null?
                                        snapshot.factory.tools.by_state.down:0;
                                    hud?.UpdateBackendSummary(
                                        "BACKEND TOOLS   "+snapshot.factory.tools.count+
                                        "     DOWN   "+down+"\n"+
                                        "BACKEND OHT     "+snapshot.factory.vehicles.count+"\n"+
                                        "3D positions: RECORDED REPLAY (not the API snapshot)");
                                }
                                else hud?.UpdateBackendSummary("API overview unavailable for this history.");
                            }
                            catch(Exception) {hud?.UpdateBackendSummary("API overview parse failed.");}
                        }
                        else hud?.UpdateBackendSummary("API overview unavailable ("+request.responseCode+").");
                    }
                }
                iteration++;
                yield return new WaitForSecondsRealtime(Mathf.Max(2f,apiPollIntervalSeconds));
            }
        }

        private void SetupCinemachine()
        {
            mainCamera=Camera.main;
            if(mainCamera==null)throw new InvalidOperationException("SampleScene must contain a Camera tagged MainCamera.");
            mainCamera.clearFlags=CameraClearFlags.SolidColor;
            mainCamera.backgroundColor=CleanroomBackdrop;
            mainCamera.GetUniversalAdditionalCameraData().antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            CinemachineBrain brain=mainCamera.GetComponent<CinemachineBrain>();
            if(brain==null)brain=mainCamera.gameObject.AddComponent<CinemachineBrain>();
            brain.DefaultBlend=new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut,cameraBlendSeconds);
            overviewCamera=new GameObject("CM_FAB_Overview").AddComponent<CinemachineCamera>();
            focusCamera=new GameObject("CM_FAB_Focus").AddComponent<CinemachineCamera>();
            overviewCamera.transform.SetParent(scene.root,false);
            focusCamera.transform.SetParent(scene.root,false);
            var lens=overviewCamera.Lens;lens.FieldOfView=49;overviewCamera.Lens=lens;
            var focusLens=focusCamera.Lens;focusLens.FieldOfView=50;focusCamera.Lens=focusLens;
            SetPriority(overviewCamera,20);SetPriority(focusCamera,10);
            UpdateOverviewCamera();
            // Avoid an initial camera blend from the arbitrary SampleScene camera pose.
            mainCamera.transform.SetPositionAndRotation(
                overviewCamera.transform.position,overviewCamera.transform.rotation);
        }
        private static void SetPriority(CinemachineCamera camera,int value)
        {
            var p=camera.Priority;p.Enabled=true;p.Value=value;camera.Priority=p;
        }
        private void Update()
        {
            if(replay==null)return;
            liveFeed?.Tick(Time.unscaledDeltaTime);
            RefreshFrameSource();
            if(liveFeed == null && playing){timeSeconds=Mathf.Min(layout.durationSeconds,timeSeconds+Time.deltaTime*playbackSpeed);
                if(timeSeconds>=layout.durationSeconds)playing=false;}
            if(changing)
            {
                waveElapsed+=DemoOwnsInput?demoOwner.FrameDelta:Time.deltaTime;
                if(waveElapsed>=hologramWaveSeconds)
                {
                    changing=false;holoMode=waveToHolo;frozenWaves.Clear();
                }
            }
            SetShaderGlobals();
            UpdateVehicles();
            ObserveDemoClock();
            float presentationDelta=DemoOwnsInput?demoOwner.FrameDelta:Time.unscaledDeltaTime;
            if(faultFocusMode)AnimateRaisedFaults(presentationDelta);
            AnimateOhtVisualScale(presentationDelta);
            if(hud!=null)hud.Tick(presentationDelta);
            if(DemoOwnsInput)demoOwner.TickAfterSimulation();
            else
            {
                HandleMouse();
                if(selected!=null)UpdateFocusCamera();
                else UpdateOverviewCamera();
            }
            if(mainCamera!=null)
            {
                Color night=new Color(.006f,.014f,.035f);
                bool toDark=holoMode||(changing&&waveToHolo);
                mainCamera.backgroundColor=Color.Lerp(mainCamera.backgroundColor,toDark?night:CleanroomBackdrop,Time.deltaTime*2.5f);
            }
            if(Time.unscaledTime-lastHudUpdate>.17f)
            {
                lastHudUpdate=Time.unscaledTime;
                UpdateMeshDetail();
                RefreshEquipmentFaults();
                RefreshFaultTargets();
                UpdateHud();
            }
        }
        private float CurrentWaveRadius()
        {
            if(scene==null)return 0f;
            float phase=Mathf.Clamp01(waveElapsed/Mathf.Max(.01f,hologramWaveSeconds));
            // Spend most of the transition over the visible FAB, then clear the distant grid.
            const float fabPhase = .73f;
            float inner = Mathf.Lerp(-.60f, scene.fabWaveRadius, phase / fabPhase);
            float outer = Mathf.Max(0f, (phase - fabPhase) / (1f - fabPhase));
            return inner + (scene.waveRadius - scene.fabWaveRadius) * outer * (.16f + .84f * outer);
        }
        private void SetShaderGlobals()
        {
            Shader.SetGlobalFloat(HoloMode,holoMode?1:0);
            Shader.SetGlobalFloat(WaveActive,changing?1:0);
            Shader.SetGlobalFloat(WaveToHolo,waveToHolo?1:0);
            Shader.SetGlobalFloat(WaveRadius,CurrentWaveRadius());
            Shader.SetGlobalVector(WaveOrigin,new Vector4(0,0,0,0));
            Shader.SetGlobalFloat(PriorCount,frozenWaves.Count);
            UpdateSelectionVisual();
            for(int i=0;i<MaxFrozenWaves;i++)
            {
                Shader.SetGlobalFloat(PriorRadius[i],i<frozenWaves.Count?frozenWaves[i].radius:0f);
                Shader.SetGlobalFloat(PriorTarget[i],i<frozenWaves.Count?frozenWaves[i].target:0f);
            }
        }
        private void ToggleMode()
        {
            // Never block a click during the wave. Keep already-rendered wave fronts
            // frozen, then start the opposite transition again at the FAB center.
            bool currentTarget=changing?waveToHolo:holoMode;
            if(changing)
            {
                if(frozenWaves.Count==MaxFrozenWaves)
                {
                    // The last four quick reversals are retained to bound shader cost.
                    // A 5th interrupt drops the oldest front only.
                    frozenWaves.RemoveAt(0);
                }
                frozenWaves.Add(new FrozenWave{
                    radius=CurrentWaveRadius(),
                    target=waveToHolo?1f:0f});
            }
            else frozenWaves.Clear();
            changing=true;
            waveToHolo=!currentTarget;
            waveElapsed=0;
            UpdateHud();
        }
        private void ToggleLive()
        {
            if (liveFeed != null || liveStartError)
            {
                liveFeed?.Dispose();
                liveFeed = null;
                liveStartError = false;
                RefreshFrameSource();
                UpdateVehicles();
                UpdateHud();
                return;
            }

            playing = false;
            try
            {
                string url = embedded ? FabWebInterop.LiveUrl :
                    string.IsNullOrWhiteSpace(liveBridgeUrl) ? FabLiveFeed.DefaultUrl() : liveBridgeUrl.Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    throw new ArgumentException("Configure an HTTP(S) simulator bridge URL.");
                liveFeed = new FabLiveFeed(this, layout, layoutBytes, url, liveBufferSeconds, embedded ? FabWebInterop.HistoryId : null);
            }
            catch (Exception error)
            {
                liveStartError = true;
                Debug.LogWarning("[FAB LIVE] " + error.Message);
            }
            UpdateHud();
        }

        private void RefreshFrameSource()
        {
            string session = liveFeed?.Session;
            if (liveSession == session) return;

            // Clear alerts from the previous run before applying the new snapshot.
            foreach (var flag in maintenanceFlags)
                if (flag.Value != 0 && searchable.TryGetValue(flag.Key, out var asset))
                    SetMaintenanceAlert(asset, 0);
            maintenanceFlags.Clear();
            liveSession = session;
            RefreshEquipmentFaults();
            RefreshFaultTargets();
        }

        private void TogglePlay()
        {
            if (liveFeed != null || liveStartError) return;
            playing = !playing;
            if (timeSeconds >= layout.durationSeconds) { timeSeconds = 0; playing = true; }
        }

        private void Seek(float t)
        {
            if (liveFeed != null || liveStartError) return;
            timeSeconds = Mathf.Clamp(t, 0, layout.durationSeconds);
            RefreshEquipmentFaults();
            RefreshFaultTargets();
            UpdateVehicles();
            UpdateHud();
        }

        private void SetSpeed(float value)
        {
            if (liveFeed != null || liveStartError) return;
            playbackSpeed = value;
            UpdateHud();
        }

        // Called by the same-origin WebGL host after its iframe handshake.
        public void ReceiveWebCommand(string json)
        {
            if (!embedded || hud == null || string.IsNullOrEmpty(json) || json.Length > 1024) return;
            FabWebInterop.Command command;
            try { command = JsonUtility.FromJson<FabWebInterop.Command>(json); }
            catch (ArgumentException) { return; }
            if(DemoOwnsInput && command?.action!="state")
            {
                PublishWebState(true,"demo_input_locked");
                return;
            }
            switch (command?.action)
            {
                case "state":
                    break;
                case "startLive":
                    if (liveFeed == null && !liveStartError) ToggleLive();
                    break;
                case "focus":
                    if (string.IsNullOrEmpty(command.id) || !searchable.TryGetValue(command.id, out var target))
                    {
                        PublishWebState(true, "unknown_id");
                        return;
                    }
                    if ((ohtOnlyMode && !target.vehicle) ||
                        (faultFocusMode && !faultTargets.Contains(target)) ||
                        (target.vehicle && !target.gameObject.activeSelf))
                    {
                        PublishWebState(true, "not_selectable");
                        return;
                    }
                    if (faultFocusMode) FocusFault(faultTargets.IndexOf(target));
                    else Focus(target);
                    break;
                case "seekReplay":
                    if (liveFeed != null || liveStartError || double.IsNaN(command.timeUs) ||
                        double.IsInfinity(command.timeUs) || command.timeUs < 0 || command.timeUs > layout.durationSeconds * 1e6)
                    {
                        PublishWebState(true, "seek_unavailable");
                        return;
                    }
                    Seek((float)(command.timeUs / 1e6));
                    break;
                default:
                    return;
            }
            PublishWebState(true);
        }

        private void PublishWebState(bool force = false, string focusError = null)
        {
            if (!embedded || (!force && Time.realtimeSinceStartupAsDouble < nextWebStateAt)) return;
            nextWebStateAt = Time.realtimeSinceStartupAsDouble + .5;
            double timeUs = FrameTimeUs;
            var records = FrameEvents.events;
            FabEvent related = null;
            MaintenanceRecord maintenance = null;
            string selectedStatus = null;
            if (selected != null)
            {
                if (!selected.vehicle)
                    maintenance = FrameEngine.MaintenanceAt(selected.id, timeUs);
                selectedStatus = selected.vehicle ? FrameEngine.Sample(selected.index, timeUs).status :
                    FabReplayEngine.DescribeMaintenance(maintenance);
                if (string.IsNullOrEmpty(maintenance?.eventId))
                {
                    for (int i = FrameEngine.EventCount(timeUs) - 1; i >= 0; i--)
                        if (records[i].target == selected.id) { related = records[i]; break; }
                }
            }

            FabWebInterop.Publish(new FabWebInterop.State
            {
                historyId = ShowingLive ? liveFeed.HistoryId : FabWebInterop.UsesTeamLayout ? FabWebInterop.HistoryId : null,
                runId = ShowingLive ? liveFeed.RunId : layout.runId,
                source = ShowingLive ? liveFeed.SourceMode : FabWebInterop.UsesTeamLayout ? "waiting" : "bundled_replay",
                simulationTimeUs = FabWebInterop.Microseconds(timeUs),
                status = liveFeed?.Status ?? (liveStartError ? "LIVE UNAVAILABLE" : "RECORDED SIMULATOR"),
                selectedId = selected?.id,
                selectedKind = selected == null ? null : selected.vehicle ? "vehicle" :
                    layout.equipment[selected.index].kind == "ordinary" ? "tool" : "equipment",
                selectedStatus = selectedStatus,
                eventId = related?.eventId ?? maintenance?.eventId,
                eventType = related?.type ?? maintenance?.type,
                confirmedSequence = ShowingLive ? liveFeed.Sequence.ToString() : null,
                confirmedTimeUs = ShowingLive ? FabWebInterop.Microseconds(liveFeed.ConfirmedTimeUs) : null,
                displayDelayWallSeconds = FabWebInterop.WallSeconds(ShowingLive ? liveFeed.DisplayDelaySeconds : null),
                observedVehicles = layout.vehicles.Length - fleetCounts[6],
                movingVehicles = fleetCounts[0],
                focusError = focusError
            });
        }

        private void Search(string query)
        {
            if(string.IsNullOrWhiteSpace(query))return;
            query=query.Trim();
            if(faultFocusMode)
            {
                int idx=faultTargets.FindIndex(x=>x.id.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
                if(idx>=0){FocusFault(idx);return;}
                Debug.LogWarning("[OHT FAB] No matching active red equipment: "+query);
                return;
            }
            if(searchable.TryGetValue(query,out var exact))
            {
                if(ohtOnlyMode&&!exact.vehicle){hud.UpdateSelected("OHT ONLY: equipment selection is disabled.");return;}
                if (!exact.gameObject.activeSelf) { hud.UpdateSelected("OHT position has not been observed."); return; }
                Focus(exact);return;
            }
            foreach(var entry in searchable)
                if(entry.Key.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 && (!ohtOnlyMode||entry.Value.vehicle) &&
                   entry.Value.gameObject.activeSelf)
                {Focus(entry.Value);return;}
            if(hud!=null)hud.UpdateSelected("No equipment or OHT ID matched:\n"+query);
        }
        private void UpdateVehicles()
        {
            double micros = FrameTimeUs;
            var frameEngine = FrameEngine;
            for(int i=0;i<scene.vehicles.Length;i++)
            {
                var visual=scene.vehicles[i];
                var s=frameEngine.Sample(i,micros);
                if (visual.gameObject.activeSelf != s.poseKnown) visual.gameObject.SetActive(s.poseKnown);
                if (!s.poseKnown)
                {
                    cachedStatus[i] = "unknown";
                    continue;
                }
                visual.transform.localPosition=s.position;
                if(s.heading.sqrMagnitude>.01f)visual.transform.localRotation=Quaternion.LookRotation(s.heading,Vector3.up);
                visual.SetCarrying(!string.IsNullOrEmpty(s.carrier));
                if (cachedStatus[i] != s.status || cachedTasks[i] != s.task)
                {
                    cachedStatus[i] = s.status;
                    cachedTasks[i] = s.task;
                    var block = vehicleAppearance;
                    visual.visual.GetPropertyBlock(block);
                    Color stateColor;
                    float alertStrength=.68f;
                    switch(s.status)
                    {
                        case "faulted": stateColor=new Color(1f,.12f,.17f);alertStrength=1f;break;
                        case "blocked": stateColor=new Color(1f,.65f,.13f);alertStrength=.92f;break;
                        case "loading": stateColor=new Color(1f,.80f,.24f);alertStrength=.86f;break;
                        case "unloading": stateColor=new Color(1f,.40f,.18f);alertStrength=.86f;break;
                        case "moving":
                            if(s.task=="pickup")stateColor=new Color(.68f,.50f,1f);
                            else if(s.task=="drop")stateColor=new Color(.12f,.72f,1f);
                            else stateColor=new Color(.40f,.66f,.80f);
                            break;
                        default: stateColor=new Color(.43f,.57f,.66f);alertStrength=.42f;break;
                    }
                    block.SetColor("_BaseColor",stateColor);
                    block.SetColor("_AlertColor",stateColor);
                    block.SetFloat("_AlertStrength",alertStrength);
                    visual.visual.SetPropertyBlock(block);
                }
            }
        }
        private void UpdateMeshDetail()
        {
            var cameraPosition = mainCamera.transform.position;
            // Switch to detailed parts at about 60 reference pixels tall, with hysteresis
            // in FabSelectable to avoid toggling the mesh while the camera orbits.
            float focalLength = 360f / Mathf.Tan(mainCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            float rangePerMeter = focalLength / 60f;
            bool showEquipmentDetail = !faultFocusMode && !ohtOnlyMode;
            foreach (var asset in scene.equipment)
            {
                if (asset == selected)
                    asset.UseDetail(true);
                else if (!showEquipmentDetail)
                    asset.UseDetail(false);
                else
                {
                    float range = asset.approximateHeight * rangePerMeter;
                    asset.UpdateDetail((asset.transform.position - cameraPosition).sqrMagnitude, range * range);
                }
            }

            float vehicleRange = rangePerMeter * .9f * ohtCurrentScale;
            foreach (var vehicle in scene.vehicles)
            {
                if (vehicle == selected)
                    vehicle.UseDetail(true);
                else if (faultFocusMode)
                    vehicle.UseDetail(false);
                else
                    vehicle.UpdateDetail((vehicle.transform.position - cameraPosition).sqrMagnitude, vehicleRange * vehicleRange);
            }
        }

        private void UpdateSelectionVisual()
        {
            Renderer renderer = null;
            if (selected != null)
            {
                renderer = faultFocusMode && raisedFaults.TryGetValue(selected.id, out var fault)
                    ? fault.proxy.visual : selected.visual;
            }

            if (highlightedRenderer != renderer)
            {
                SetSelectionOutline(highlightedRenderer, 0f);
                highlightedRenderer = renderer;
                SetSelectionOutline(renderer, 1f);
            }

            if (renderer == null)
            {
                Shader.SetGlobalVector(FocusRing, Vector4.zero);
                return;
            }

            var bounds = renderer.bounds;
            float radius = Mathf.Clamp(Mathf.Max(bounds.extents.x, bounds.extents.z) + 1.1f, 1.5f, 7f);
            bool alert = selected.vehicle
                ? cachedStatus[selected.index] == "faulted"
                : maintenanceFlags.TryGetValue(selected.id, out int active) && active == 2;
            Shader.SetGlobalVector(FocusRing, new Vector4(bounds.center.x, bounds.center.z, radius, alert ? 2f : 1f));
        }

        private void SetSelectionOutline(Renderer renderer, float strength)
        {
            if (renderer == null) return;
            renderer.GetPropertyBlock(vehicleAppearance);
            vehicleAppearance.SetFloat(SelectedOutline, strength);
            renderer.SetPropertyBlock(vehicleAppearance);
        }

        private void RefreshEquipmentFaults()
        {
            double micros = FrameTimeUs;
            var frameEngine = FrameEngine;
            // Only source equipment that has maintenance records needs state-dependent material updates.
            foreach (string id in frameEngine.MaintenanceEquipmentIds)
            {
                if (!searchable.TryGetValue(id, out var asset) || asset.vehicle) continue;
                var record = frameEngine.MaintenanceAt(id, micros);
                int alert = FabReplayEngine.IsFault(record) ? 2 : record?.type == "maintenance_started" ? 1 : 0;
                if (maintenanceFlags.TryGetValue(id, out int previous) && previous == alert) continue;
                maintenanceFlags[id] = alert;
                SetMaintenanceAlert(asset, alert);
            }
        }

        private void SetMaintenanceAlert(FabSelectable asset, int alert)
        {
            asset.visual.GetPropertyBlock(equipmentAppearance);
            equipmentAppearance.SetColor("_AlertColor", alert == 1 ? new Color(1f, .65f, .15f) : new Color(1f, .07f, .13f));
            equipmentAppearance.SetFloat("_AlertStrength", alert != 0 ? 1f : 0f);
            asset.visual.SetPropertyBlock(equipmentAppearance);
        }

        private void UpdateHud()
        {
            if(hud==null)return;
            Array.Clear(fleetCounts, 0, fleetCounts.Length);
            double micros = FrameTimeUs;
            var frameEngine = FrameEngine;
            var frameEvents = FrameEvents;
            bool showingLive = ShowingLive;
            int count = frameEngine.EventCount(micros);
            bool teamWindow = showingLive && !string.IsNullOrEmpty(liveFeed.HistoryId);
            for(int i=0;i<frameEngine.VehicleCount;i++)
            {
                switch (cachedStatus[i])
                {
                    case "moving": fleetCounts[0]++; break;
                    case "blocked": fleetCounts[1]++; break;
                    case "faulted": fleetCounts[2]++; break;
                    case "loading": fleetCounts[3]++; break;
                    case "unloading": fleetCounts[4]++; break;
                    case "idle": fleetCounts[5]++; break;
                    default: fleetCounts[6]++; break;
                }
            }
            if(selected==null || selected.vehicle)
                hud.UpdateDonut(fleetCounts);
            hud.UpdateMetrics(layout.equipment.Length, layout.rails.Length, layout.vehicles.Length,
                bayCount, fleetCounts[0], fleetCounts[1], fleetCounts[2], frameEngine.MaintenanceCount(micros),
                frameEngine.DeliveredCount(micros), teamWindow ? liveFeed.Sequence :
                    count + (showingLive ? liveFeed.EventsBeforeWindow : 0),
                frameEvents.events.Length, showingLive, teamWindow);
            // The same PREV/NEXT panel handles both red equipment and OHTs.
            int navigatorIndex=faultFocusMode?faultIndex:(selected!=null&&selected.vehicle?selected.index:0);
            int navigatorCount=faultFocusMode?faultTargets.Count:scene.vehicles.Length;
            bool navigatorSelection=selected!=null &&
                (faultFocusMode?!selected.vehicle:(ohtOnlyMode&&selected.vehicle));
            hud.UpdateSpecialModes(faultFocusMode,ohtOnlyMode,navigatorIndex,navigatorCount,navigatorSelection);
            hud.UpdateSelectionHeading(selected != null ? selected.id : null);
            if(selected==null)
            {
                hud.UpdateSelected(faultFocusMode?
                    "Click a floating red equipment to inspect it.\nIf none are visible, seek another replay time.":
                    ohtOnlyMode?
                    "Click an enlarged OHT to inspect it.\nThen use PREV / NEXT to browse all vehicles.":
                    (Time.unscaledTime<selectionHintUntil ? selectionHint :
                    "LEFT CLICK: select asset\nLEFT DRAG: move the FAB map\nRIGHT DRAG: orbit camera\nWHEEL: zoom   |   ESC: overview"));
                hud.UpdateSelectionNote(faultFocusMode?
                    "Red equipment has an observed breakdown or injected fault.":
                    "PIE: whole-fleet OHT states at the selected replay time. Asset-specific health telemetry is not available.");
            }
            else if(selected.vehicle)
            {
                var s=frameEngine.Sample(selected.index,micros);
                var r=layout.rails[s.railIndex];
                hud.UpdateSelected(!s.poseKnown ? "OHT POSE NOT OBSERVED" :
                    "STATUS  "+s.status.ToUpperInvariant()+"\nRAIL  "+r.id+
                    "\nBAY  "+r.bay+"\nTASK  "+Blank(s.task)+"\nTRANSFER  "+Blank(s.transfer)+
                    "\nLOT  "+Blank(s.lot)+"\nCARRIER  "+Blank(s.carrier)+"\nPORT  "+Blank(s.port));
                hud.UpdateSelectionNote("Selected vehicle is included in the fleet pie. OHT colors indicate task/status: pickup=purple, delivery=blue, load=yellow, unload=orange, blocked=amber, fault=red.");
            }
            else
            {
                var eq=layout.equipment[selected.index];
                int sameArea=0;
                foreach(var otherEquipment in layout.equipment)
                    if(otherEquipment.area==eq.area)sameArea++;
                float areaRatio=100f*sameArea/layout.equipment.Length;
                hud.UpdateAreaShare(sameArea,layout.equipment.Length,eq.area);
                int relatedEvents=0;
                for(int index=0;index<count;index++)
                {
                    var sourceEvent=frameEvents.events[index];
                    if(sourceEvent.target==eq.id)relatedEvents++;
                }
                hud.UpdateSelected("AREA  "+eq.area+"\nBAY  "+eq.bay+
                    "\nGROUP  "+eq.group+"\nTYPE  "+eq.kind+
                    "\nCURRENT MAINTENANCE\n"+frameEngine.MaintenanceStatus(eq.id,micros)+
                    (showingLive ? "\nRECENT RELATED EVENTS  " : "\nRELATED EVENTS  ")+relatedEvents+
                    "\nSAME AREA  "+sameArea+" / "+layout.equipment.Length+
                    " ("+areaRatio.ToString("0.0")+"%)");
                hud.UpdateSelectionNote("Share of recorded FAB equipment in this process area.");
            }
            var sb=new StringBuilder();
            int shown=0;
            for(int i=count-1;i>=0 && shown<5;i--)
            {
                var evt=frameEvents.events[i];
                if(selected!=null && evt.target!=selected.id)continue;
                sb.AppendFormat("{0:00}:{1:00}  {2}\n",(int)(evt.timeUs/6e7),(int)(evt.timeUs/1e6)%60,evt.type);
                if(!string.IsNullOrEmpty(evt.target))sb.Append("  ").Append(evt.target).Append('\n');
                sb.Append('\n');shown++;
            }
            hud.UpdateEvents(sb.Length==0?
                (selected!=null ? (showingLive ? "No matching target events in the live window" :
                    "No matching target events in this recording so far") : "No events at this time")
                :sb.ToString());
            string liveStatus = liveFeed?.Status ?? (liveStartError ? "LIVE UNAVAILABLE" : null);
            if (liveStatus != null && !showingLive) liveStatus += " / RECORDED VIEW";
            if (showingLive && liveFeed.Rate > 1f) liveStatus += $" / {liveFeed.Rate:0}x";
            hud.UpdateSourceMode(liveStatus, liveStartError || (liveFeed?.Unavailable ?? false),
                liveFeed?.DisplayDelaySeconds, liveFeed?.BufferSeconds, liveFeed?.LastDataAgeSeconds);
            hud.UpdateViewMode(changing ? waveToHolo : holoMode, changing);
            hud.UpdateTimeline((float)(micros / 1e6), showingLive ? liveFeed.HorizonSeconds : layout.durationSeconds,
                playing, changing ? waveToHolo : holoMode, playbackSpeed, showingLive ? liveFeed.RunId : layout.runId);
            PublishWebState();
        }
        private static string Blank(string s)=>string.IsNullOrEmpty(s)?"—":s;
        private void Focus(FabSelectable obj)
        {
            selected=obj;
            if (!faultFocusMode) obj.UseDetail(true);
            if(faultFocusMode)
            {
                int idx=faultTargets.FindIndex(asset=>asset.id==obj.id);
                if(idx>=0)faultIndex=idx;
            }
            // Larger OHT-only proxies need a wider focused framing.
            focusDistance=obj.vehicle?(ohtOnlyMode?Mathf.Clamp(5f*ohtOnlyDisplayScale,9f,18f):7f):Mathf.Clamp(
                Mathf.Max(layout.equipment[obj.index].w,layout.equipment[obj.index].d,obj.approximateHeight)*2.8f,
                8f,38f);
            focusPitch=28;focusYaw=35;
            if (!obj.vehicle && !faultFocusMode && obj.kind != "stocker")
            {
                // Frame the tool from below the overhead rails at the start of a normal inspection.
                const float cameraHeight = 5.25f;
                float rise = cameraHeight - obj.approximateHeight * .55f;
                focusPitch = Mathf.Clamp(Mathf.Asin(Mathf.Clamp01(rise / focusDistance)) * Mathf.Rad2Deg, 8f, 22f);
                focusYaw = 49f;
            }
            var lens = focusCamera.Lens;
            lens.FieldOfView = 50f;
            focusCamera.Lens = lens;
            UpdateFocusCamera();
            SetPriority(overviewCamera,10);SetPriority(focusCamera,20);
            if(hud!=null)hud.SetSelectionPanelVisible(true);
            UpdateHud();
        }
        // The red-equipment queue is derived exclusively from the active source
        // maintenance state. No fake alerts are injected or source positions modified.
        private void RefreshFaultTargets()
        {
            if(!faultFocusMode || replay==null)return;
            string oldId=selected!=null?selected.id:null;
            faultTargets.Clear();
            foreach(var e in scene.equipment)
                if(maintenanceFlags.TryGetValue(e.id,out int active) && active == 2)
                    faultTargets.Add(e);
            faultTargets.Sort((a,b)=>string.CompareOrdinal(a.id,b.id));

            // Remove recovered faults; create newly faulted visual-only proxies.
            var retired=new List<string>();
            foreach(var pair in raisedFaults)
                if(!faultTargets.Exists(asset=>asset.id==pair.Key))retired.Add(pair.Key);
            foreach(string id in retired)RemoveRaisedFault(id);
            foreach(var asset in faultTargets)
                if(!raisedFaults.ContainsKey(asset.id))CreateRaisedFault(asset);

            int oldIndex=faultTargets.FindIndex(asset=>asset.id==oldId);
            if(oldIndex<0)
            {
                // Never select or move the camera automatically on fault entry/change.
                faultIndex=0;
                DeselectKeepingView();
            }
            else faultIndex=oldIndex;
        }
        private void CreateRaisedFault(FabSelectable asset)
        {
            // Copy ONLY the existing visual. The original asset remains in place,
            // with its physical collider disabled while Fault Focus is active.
            var clone=Instantiate(asset.visual.gameObject);
            clone.name="FLOATING FAULT / visual only / "+asset.id;
            clone.transform.SetParent(scene.root,true);
            clone.transform.position=asset.visual.transform.position;
            clone.transform.rotation=asset.visual.transform.rotation;
            clone.transform.localScale=asset.visual.transform.lossyScale;
            foreach(var collider in clone.GetComponents<Collider>())collider.enabled=false;
            var proxy=clone.AddComponent<FabSelectable>();
            proxy.id=asset.id;proxy.index=asset.index;proxy.vehicle=false;
            proxy.visual=clone.GetComponent<Renderer>();
            clone.GetComponent<MeshFilter>().sharedMesh = asset.DetailedMesh;
            // Newly appearing faults may be created while their original is ghosted.
            // The raised clone must ALWAYS use the real red hologram material.
            proxy.visual.sharedMaterial=scene.material;
            proxy.approximateHeight=asset.approximateHeight;
            // The primitive's unit cube hitbox automatically scales with the raised mesh.
            // Collider is deliberately larger than the visual to reduce misclicks.
            var selectableHitbox=clone.AddComponent<BoxCollider>();
            selectableHitbox.size=new Vector3(1.7f,1.25f,1.7f);
            var props=new MaterialPropertyBlock();
            asset.visual.GetPropertyBlock(props);
            props.SetColor("_AlertColor",new Color(1f,.12f,.18f));
            props.SetFloat("_AlertStrength",1f);
            props.SetFloat(SelectedOutline, 0f);
            proxy.visual.SetPropertyBlock(props);
            var raised=new RaisedFault{
                asset=asset,proxy=proxy,gameObject=clone,
                start=asset.visual.transform.position,
                end=asset.visual.transform.position+Vector3.up*Mathf.Max(3f,asset.approximateHeight*1.15f),
                baseScale=asset.visual.transform.lossyScale,animation=0f};
            raisedFaults[asset.id]=raised;
        }
        private void AnimateRaisedFaults(float dt)
        {
            foreach(var value in raisedFaults.Values)
            {
                value.animation=Mathf.Min(1f,value.animation+Mathf.Max(0f,dt)/.55f);
                float t=Mathf.SmoothStep(0f,1f,value.animation);
                value.gameObject.transform.position=Vector3.Lerp(value.start,value.end,t);
                value.gameObject.transform.localScale=Vector3.Lerp(value.baseScale,
                    value.baseScale*faultFocusDisplayScale,t);
            }
        }
        private void RemoveRaisedFault(string id)
        {
            if(!raisedFaults.TryGetValue(id,out var value))return;
            if(value.gameObject!=null)Destroy(value.gameObject);
            raisedFaults.Remove(id);
        }
        private void RemoveRaisedFaults()
        {
            var ids=new List<string>(raisedFaults.Keys);
            foreach(var id in ids)RemoveRaisedFault(id);
        }
        private void ToggleFaultFocus()
        {
            faultFocusMode = !faultFocusMode;
            DeselectKeepingView();
            if (faultFocusMode)
            {
                ohtOnlyMode = false;
                if (!(changing ? waveToHolo : holoMode)) ToggleMode();
                RefreshFaultTargets();
            }
            else RemoveRaisedFaults();

            ApplyModeVisibility();
            UpdateHud();
        }
        private void CycleOnlyTarget(int direction)
        {
            // The detail panel navigator is shown only after the operator clicks a target.
            if(faultFocusMode)
            {
                if(selected==null||selected.vehicle||faultTargets.Count==0)return;
                FocusFault((faultIndex+direction+faultTargets.Count)%faultTargets.Count);
            }
            else if(ohtOnlyMode)
            {
                int count=scene.vehicles.Length;
                if(selected==null||!selected.vehicle||count==0)return;
                // Stable simulator layout order, circular navigation: 200 -> 1 and 1 -> 200.
                for (int step = 1; step <= count; step++)
                {
                    int next = (selected.index + direction * step + count) % count;
                    if (!scene.vehicles[next].gameObject.activeSelf) continue;
                    Focus(scene.vehicles[next]);
                    break;
                }
            }
        }
        private void FocusFault(int index)
        {
            if(index<0||index>=faultTargets.Count)return;
            faultIndex=index;
            Focus(faultTargets[index]);
        }
        private void ToggleOhtOnly()
        {
            if(faultFocusMode)
            {
                faultFocusMode=false;
                RemoveRaisedFaults();
            }
            ohtOnlyMode=!ohtOnlyMode;
            if (ohtOnlyMode) DeselectKeepingView();
            ApplyModeVisibility();
            UpdateHud();
        }

        private void DeselectKeepingView()
        {
            if (selected != null)
            {
                // Transfer the rendered view to the map camera, including during a focus blend.
                if (!overviewFromFocus)
                {
                    mapYaw = overviewYaw;
                    mapPitch = overviewPitch;
                }
                overviewFromFocus = true;
                var view = mainCamera.transform;
                Vector3 forward = view.forward;
                overviewDistance = focusDistance;
                overviewTarget = view.position + forward * overviewDistance;
                overviewYaw = Mathf.Atan2(-forward.x, forward.z) * Mathf.Rad2Deg;
                overviewPitch = Mathf.Asin(Mathf.Clamp(-forward.y, -1f, 1f)) * Mathf.Rad2Deg;
                var lens = overviewCamera.Lens;
                lens.FieldOfView = mainCamera.fieldOfView;
                overviewCamera.Lens = lens;
                focusCamera.Lens = lens;
                focusCamera.transform.SetPositionAndRotation(view.position, view.rotation);
                UpdateOverviewCamera();
                selected = null;
                SetPriority(overviewCamera, 20);
                SetPriority(focusCamera, 10);
            }
            hud?.SetSelectionPanelVisible(false);
        }
        private void BeginOhtVisualScale(float target)
        {
            target=Mathf.Max(1f,target);
            // Repeated visibility refreshes must not restart a running transition.
            if(Mathf.Abs(target-ohtScaleTarget)<.0001f)return;
            ohtScaleFrom=ohtCurrentScale;
            ohtScaleTarget=target;
            ohtScaleElapsed=0f;
            ohtScaleAnimating=true;
        }

        private void AnimateOhtVisualScale(float dt)
        {
            if(!ohtScaleAnimating || scene==null)return;
            ohtScaleElapsed=Mathf.Min(OhtScaleDuration,ohtScaleElapsed+Mathf.Max(0f,dt));
            float t=Mathf.SmoothStep(0f,1f,ohtScaleElapsed/OhtScaleDuration);
            ohtCurrentScale=Mathf.Lerp(ohtScaleFrom,ohtScaleTarget,t);
            // Only the proxy size changes. Replay coordinates/vehicle headings stay intact.
            foreach(var vehicle in scene.vehicles)
                if(vehicle!=null)vehicle.transform.localScale=FabSceneBuilder.VehicleSize*ohtCurrentScale;
            if(ohtScaleElapsed>=OhtScaleDuration)
            {
                ohtCurrentScale=ohtScaleTarget;
                ohtScaleAnimating=false;
            }
        }

        private void ApplyModeVisibility()
        {
            if(scene==null)return;
            BeginOhtVisualScale(ohtOnlyMode?ohtOnlyDisplayScale:1f);
            // Keep the other objects on-screen as low-contrast, translucent context.
            // Disable ONLY their colliders so they cannot intercept the operator's click.
            bool dimEquipment=faultFocusMode||ohtOnlyMode;
            foreach(var e in scene.equipment)
            {
                e.gameObject.SetActive(true);
                e.visual.sharedMaterial=dimEquipment?ghostMaterial:scene.material;
                var collider=e.GetComponent<Collider>();
                if(collider!=null)collider.enabled=!dimEquipment;
            }
            foreach(var v in scene.vehicles)
            {
                v.gameObject.SetActive(true);
                v.visual.sharedMaterial=faultFocusMode?ghostMaterial:scene.material;
                var collider=v.GetComponent<Collider>();
                if(collider!=null)collider.enabled=!faultFocusMode;
                // OHT scale is animated by AnimateOhtVisualScale instead of snapping here.
                // Keep the enlarged proxy easy to click without excessive overlap.
                var hitbox=collider as BoxCollider;
                if(hitbox!=null)
                    hitbox.size=ohtOnlyMode?new Vector3(1.05f,1.15f,1.05f):
                        new Vector3(1.3f,1.8f,1.3f);
            }
            foreach(var rail in scene.railRenderers)
            {
                rail.enabled=true;
                rail.sharedMaterial=(faultFocusMode||ohtOnlyMode)?ghostMaterial:scene.material;
            }
            if(scene.floorRenderer!=null)scene.floorRenderer.enabled=true;
            scene.material.SetFloat("_FabContactStrength", dimEquipment ? 0f : 1f);
        }

        private Vector3 TargetPosition()
        {
            if(selected==null)return Vector3.zero;
            if(faultFocusMode && raisedFaults.TryGetValue(selected.id,out var raised))
                return raised.gameObject.transform.position;
            if(selected.vehicle)return selected.transform.position;
            return selected.transform.position+Vector3.up*selected.approximateHeight*.55f;
        }
        private void ReturnOverview()
        {
            faultFocusMode=false;
            ohtOnlyMode=false;
            RemoveRaisedFaults();
            selected=null;
            ApplyModeVisibility();
            overviewTarget=Vector3.zero;
            overviewDistance=initialOverviewDistance;
            if (overviewFromFocus)
            {
                overviewYaw = mapYaw;
                overviewPitch = mapPitch;
                var lens = overviewCamera.Lens;
                lens.FieldOfView = 49f;
                overviewCamera.Lens = lens;
                overviewFromFocus = false;
                UpdateOverviewCamera();
            }
            SetPriority(overviewCamera,20);SetPriority(focusCamera,10);
            if(hud!=null)hud.SetSelectionPanelVisible(false);
            UpdateHud();
        }
        private void UpdateFocusCamera()
        {
            if(selected==null || focusCamera==null)return;
            Vector3 target=TargetPosition();
            float y=focusPitch*Mathf.Deg2Rad,x=focusYaw*Mathf.Deg2Rad;
            Vector3 offset=new Vector3(Mathf.Sin(x)*Mathf.Cos(y),Mathf.Sin(y),-Mathf.Cos(x)*Mathf.Cos(y))*focusDistance;
            focusCamera.transform.position=target+offset;
            focusCamera.transform.rotation=Quaternion.LookRotation(target-focusCamera.transform.position,Vector3.up);
        }
        private void UpdateOverviewCamera()
        {
            if(overviewCamera==null)return;
            float p=overviewPitch*Mathf.Deg2Rad,y=overviewYaw*Mathf.Deg2Rad;
            Vector3 off=new Vector3(Mathf.Sin(y)*Mathf.Cos(p),Mathf.Sin(p),-Mathf.Cos(y)*Mathf.Cos(p))*overviewDistance;
            overviewCamera.transform.position=overviewTarget+off;
            overviewCamera.transform.rotation=Quaternion.LookRotation(-off,Vector3.up);
        }
        // The UI Toolkit panels are screen overlays. We only capture pointer operations
        // in the 3D viewport, so clicking a HUD control never pans or selects the FAB.
        private bool IsOverHud(Vector2 pos) => hud != null && hud.ContainsScreenPoint(pos);

        private void HandleMouse()
        {
            if(demoInputReleasedFrame==Time.frameCount)return;
            if(mainCamera==null)return;
            Vector2 pos=MousePos();
            bool overHud=IsOverHud(pos);
            if(MouseLeftClick())
            {
                pointerStartedInMap=!overHud;
                pointerDragging=false;
                mousePressedAt=pos;
                previousPointer=pos;
            }
            if(pointerStartedInMap && MouseLeftHeld() && !overHud)
            {
                if(!pointerDragging && Vector2.Distance(mousePressedAt,pos)>6f)
                    pointerDragging=true;
                if(pointerDragging && selected==null)
                    PanOverview(previousPointer,pos);
                previousPointer=pos;
            }
            if(MouseLeftReleased())
            {
                if(pointerStartedInMap && !pointerDragging && !overHud)
                    PickAt(pos);
                pointerStartedInMap=false;
                pointerDragging=false;
            }
            if(MouseRightDrag() && !overHud)
            {
                Vector2 delta=MouseDelta();
                if(selected!=null)
                {
                    focusYaw+=delta.x*.20f;
                    focusPitch=Mathf.Clamp(focusPitch-delta.y*.18f,8,82);
                }
                else
                {
                    overviewYaw+=delta.x*.18f;
                    overviewPitch=Mathf.Clamp(overviewPitch-delta.y*.15f, overviewFromFocus ? 8f : 25f, 83f);
                }
            }
            float scroll=MouseScroll();
            if(Mathf.Abs(scroll)>.01f&&!overHud)
            {
                if(selected!=null)focusDistance=Mathf.Clamp(focusDistance-scroll*.015f,3.8f,75);
                else if (overviewFromFocus && overviewDistance < 32f)
                    overviewDistance = Mathf.Clamp(overviewDistance - scroll * .04f, 3.8f, 750f);
                else overviewDistance=Mathf.Clamp(overviewDistance-scroll*.25f,32f,750f);
            }
            if(EscapeDown())ReturnOverview();
        }

        private void PickAt(Vector2 position)
        {
            Ray ray=mainCamera.ScreenPointToRay(position);
            // Do not let a stray floor/other collider swallow the click.
            var hits=Physics.RaycastAll(ray,2200f,~0,QueryTriggerInteraction.Collide);
            FabSelectable nearest=null;
            float minDistance=float.MaxValue;
            foreach(var hit in hits)
            {
                var target=hit.collider.GetComponentInParent<FabSelectable>();
                if(target==null || hit.distance>=minDistance)continue;
                if(faultFocusMode)
                {
                    // Only raised fault clones are selectable, never the ghost equipment.
                    if(!raisedFaults.TryGetValue(target.id,out var raised) || raised.proxy!=target)continue;
                    target=raised.asset;
                }
                else if(ohtOnlyMode && !target.vehicle)continue;
                nearest=target;minDistance=hit.distance;
            }
            if(nearest!=null)
            {
                Focus(nearest);
                Debug.Log("[OHT FAB] Selected "+nearest.id);
            }
            else
            {
                selectionHint="No selectable equipment at that cursor position. Try zooming in or use FOCUS ID.";
                selectionHintUntil=Time.unscaledTime+4f;
                UpdateHud();
            }
        }

        private void PanOverview(Vector2 from,Vector2 to)
        {
            // Both cursor rays intersect the horizontal FAB plane. Their delta
            // moves the world in the same direction as the user's left drag.
            var plane=new Plane(Vector3.up,Vector3.zero);
            Ray before=mainCamera.ScreenPointToRay(from);
            Ray after=mainCamera.ScreenPointToRay(to);
            if(!plane.Raycast(before,out float t0) || !plane.Raycast(after,out float t1))return;
            Vector3 delta=before.GetPoint(t0)-after.GetPoint(t1);
            overviewTarget+=delta;
            overviewTarget.x=Mathf.Clamp(overviewTarget.x,-175f,175f);
            overviewTarget.z=Mathf.Clamp(overviewTarget.z,-95f,95f);
        }

        private static Vector2 MousePos()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null?Mouse.current.position.ReadValue():Vector2.zero;
#else
            return Input.mousePosition;
#endif
        }
        private static bool MouseLeftClick()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null && Mouse.current.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }
        private static bool MouseLeftHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null && Mouse.current.leftButton.isPressed;
#else
            return Input.GetMouseButton(0);
#endif
        }
        private static bool MouseLeftReleased()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null && Mouse.current.leftButton.wasReleasedThisFrame;
#else
            return Input.GetMouseButtonUp(0);
#endif
        }
        private static bool MouseRightDrag()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null&&Mouse.current.rightButton.isPressed;
#else
            return Input.GetMouseButton(1);
#endif
        }
        private static Vector2 MouseDelta()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null?Mouse.current.delta.ReadValue():Vector2.zero;
#else
            return new Vector2(Input.GetAxis("Mouse X")*8,Input.GetAxis("Mouse Y")*8);
#endif
        }
        private static float MouseScroll()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current!=null?Mouse.current.scroll.ReadValue().y:0f;
#else
            return Input.mouseScrollDelta.y*120;
#endif
        }
        private static bool EscapeDown()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current!=null&&Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }
        private void OnDestroy()
        {
            if(demoOwner!=null)demoOwner.StopDemo();
            Shader.SetGlobalFloat(HoloMode,0);Shader.SetGlobalFloat(WaveActive,0);
            RemoveRaisedFaults();
            Shader.SetGlobalFloat(PriorCount,0f);
            Shader.SetGlobalVector(FocusRing, Vector4.zero);
            if(ghostMaterial!=null)Destroy(ghostMaterial);
            liveFeed?.Dispose();
            if(hud!=null)hud.Dispose();
            if(scene!=null&&scene.root!=null)Destroy(scene.root.gameObject);
            if(scene!=null&&scene.material!=null)Destroy(scene.material);
            if(scene!=null&&scene.contactShadows!=null)Destroy(scene.contactShadows);
            if (scene != null)
                foreach (var mesh in scene.ownedMeshes) Destroy(mesh);
        }
        private void OnGUI()
        {
            if(string.IsNullOrEmpty(startupError))return;
            GUI.Box(new Rect(20,20,Mathf.Min(Screen.width-40,780),130),"OHT FAB STARTUP ERROR");
            GUI.Label(new Rect(32,54,730,85),startupError.Substring(0,Mathf.Min(420,startupError.Length)));
        }
    }
}
