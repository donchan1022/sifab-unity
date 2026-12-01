using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Cinemachine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace OHTFab
{
    public enum FabDemoShotKind { Overview, HologramTransition, OhtFollow, LogisticsFlow, FaultFocus, EquipmentDetails, OverviewReturn, DashboardHandoff }
    public enum FabDemoSpace { FabRelative, World, TargetOffset }
    public enum FabDemoView { Keep, Cleanroom, Hologram }
    public enum FabDemoFilter { Normal, OhtOnly, FaultFocus }
    public enum FabDemoDataMode { CurrentSource, RecordedReplay }
    public enum FabDemoProgram { QuickTour, NarratedFlyover }

    [Serializable]
    public sealed class FabDemoShot
    {
        public string name="Camera shot";
        public bool enabled=true;
        public FabDemoShotKind kind;
        [Min(.1f)] public float duration=5;
        [Tooltip("Ease from the currently rendered camera into this shot; included in Duration.")]
        [Min(.05f)] public float transitionSeconds=1.5f;
        [Tooltip("0 uses Duration. MovementSpeed multiplies progress along the camera path.")]
        [Min(0)] public float travelSeconds;
        [Min(.01f)] public float movementSpeed=1;
        public AnimationCurve ease=AnimationCurve.EaseInOut(0,0,1,1);
        public FabDemoSpace positionSpace=FabDemoSpace.FabRelative;
        [Tooltip("FabRelative: X/Z multiply FAB width/depth; Y multiplies max(width, depth). TargetOffset is in metres.")]
        public Vector3 startPosition=new Vector3(-.55f,.85f,-.95f);
        public Vector3 endPosition=new Vector3(-.40f,.80f,-1.05f);
        public bool lookAtSubject=true;
        [Tooltip("Keep the whole FAB inside a 10% safe border on overview shots. Disable for exact manual framing.")]
        public bool frameWholeFab=true;
        [Tooltip("Dashboard Handoff can land on the starting wide operator view. Turn off to use the authored end pose.")]
        public bool matchOpeningOverview;
        public Vector3 lookAtOffset;
        [Tooltip("Parallel camera and aim travel in world metres over this shot. Handoff uses its own landing pose.")]
        public Vector3 trackingTravel;
        [Tooltip("Optional starting appearance. The delayed View transition follows from this appearance.")]
        public FabDemoView entryView=FabDemoView.Keep;
        public Vector3 startEuler=new Vector3(45,35,0),endEuler=new Vector3(45,45,0);
        [Range(10,100)] public float startFov=49,endFov=49;
        [Tooltip("Optional exact source ID. Invalid IDs fall back to a valid observed target.")]
        public string preferredTargetId="";
        [Min(.1f)] public float trackingDamping=5;
        [Min(1)] public float logisticsRadius=80;
        [Range(2,32)] public int logisticsMaxVehicles=12;
        public FabDemoView view=FabDemoView.Keep;
        [Min(0)] public float viewChangeDelay;
        [Min(.1f)] public float hologramWaveSeconds=3.2f;
        public FabDemoFilter filter=FabDemoFilter.Normal;
        public bool showHud;
        public bool showDetails;
        [Min(0)] public float detailsDelay=.4f;
        [Min(.05f)] public float uiFadeSeconds=.6f;
    }

    // Owns only a temporary virtual camera and presentation state. It never writes source data.
    [DisallowMultipleComponent, RequireComponent(typeof(FabBootstrap)), DefaultExecutionOrder(-200)]
    public sealed class FabCinematicDemoController : MonoBehaviour
    {
        [Header("Playback — F10 start / ESC restore")]
        public FabDemoProgram program;
        public bool loop;
        public bool playOnStart;
        public bool stopOnFocusLost;
        [Tooltip("CurrentSource keeps the live feed. RecordedReplay is opt-in and requires the existing Replay source.")]
        public FabDemoDataMode dataMode=FabDemoDataMode.CurrentSource;
        [Tooltip("On local Replay, play at RecordedPlaybackSpeed during the demo, then restore play/pause and speed. Live is unaffected.")]
        public bool playRecordedSource=true;
        [Min(.01f)] public float recordedPlaybackSpeed=1;
        [Min(0)] public float recordedStartSeconds=600;
        [Header("Narrated flyover")]
        [Tooltip("With Current Source and Play Recorded Source, cue the bundled Replay for each narrated take and restore its clock on exit. Live continues from its current time.")]
        public bool cuePresentationReplay=true;
        [Min(0)] public float presentationReplayStartSeconds=564f;
        [Tooltip("Maximum cruise speed, in metres per second, when following the aerial path or acquiring a new target.")]
        [Min(1)] public float aerialCruiseSpeed=17f;
        [Tooltip("Maximum aiming speed while tracking, in degrees per second.")]
        [Min(1)] public float aerialPanSpeed=10f;
        [Header("Optional additional operator input scripts")]
        [Tooltip("Only input scripts. Never assign the FAB, live feed, data movement or CinemachineBrain.")]
        public Behaviour[] additionalInputBehaviours=Array.Empty<Behaviour>();
        [Header("Shots — drag to reorder; timing includes camera transitions")]
        public List<FabDemoShot> shots=CreateDefaultShots();
        public List<FabDemoShot> presentationShots=CreatePresentationShots();
        public List<FabDemoShot> ConfiguredShots => program==FabDemoProgram.NarratedFlyover ? presentationShots : shots;

        public bool IsRunning { get; private set; }
        public int CurrentShotIndex { get; private set; }=-1;
        public int CompletedLoops { get; private set; }
        public bool UsingFallback { get; private set; }
        public string CurrentTargetId => subject!=null?subject.id:null;
        public float ElapsedSeconds { get; private set; }
        public float TotalDuration
        {
            get {float total=0;if(ConfiguredShots!=null)foreach(var shot in ConfiguredShots)if(shot!=null && shot.enabled)total+=SafeDuration(shot.duration);return total;}
        }
        public float FrameDelta => Mathf.Max(0,Time.captureDeltaTime>0?Time.captureDeltaTime:Time.unscaledDeltaTime);

        private FabBootstrap fab;
        private CinemachineCamera demoCamera;
        private object savedState;
        private bool savedCursorVisible,startedAutomatically,finishNextTick;
        private CursorLockMode savedCursorLock;
        private readonly Dictionary<Behaviour,bool> savedInputs=new Dictionary<Behaviour,bool>();
        private readonly List<FabDemoShot> activeShots=new List<FabDemoShot>();
        private readonly List<int> sourceIndices=new List<int>();
        private int activeIndex;
        private float shotElapsed,transitionStarted,nextTargetAttempt,nextGroupAttempt;
        private bool viewChanged,targetInitialized,fallbackWarning;
        private Vector3 entryPosition,trackedPosition;
        private Quaternion entryRotation;
        private float entryFov;
        private FabSelectable subject,lastVehicle,lastFault;
        private Bounds fabBounds,groupBounds;
        private readonly FabPresentationFlight flight=new FabPresentationFlight();
        private bool narratedTake;

        internal float? ReplayCue(bool hasLiveSource)
        {
            if(hasLiveSource)return null;
            if(dataMode==FabDemoDataMode.RecordedReplay)return recordedStartSeconds;
            if(narratedTake && cuePresentationReplay && playRecordedSource)return presentationReplayStartSeconds;
            return null;
        }

        public bool TryGetAuthoringReference(out Bounds bounds,out Vector3 target)
        {
            bounds=default;target=Vector3.zero;
            if(fab==null)fab=GetComponent<FabBootstrap>();
            if(fab==null || !fab.DemoReady)return false;
            bounds=fab.DemoBounds;
            target=subject!=null?fab.DemoTargetPosition(subject):fab.DemoSelectedPosition;
            return true;
        }

        private void Awake(){fab=GetComponent<FabBootstrap>();}
        private void Update()
        {
            if(IsRunning)
            {
                if(EscapePressed() || fab==null || !fab.DemoReady)StopDemo();
                return;
            }
            if(StartPressed())StartDemo();
            else if(playOnStart && !startedAutomatically && fab!=null && fab.DemoReady)
            {startedAutomatically=true;StartDemo();}
        }

        [ContextMenu("Start Demo (Play Mode)")]
        public void StartDemo()
        {
            if(!Application.isPlaying || IsRunning)return;
            if(fab==null)fab=GetComponent<FabBootstrap>();
            if(fab==null || !fab.DemoReady){Debug.LogWarning("[FAB DEMO] Wait for FAB initialization.",this);return;}
            activeShots.Clear();sourceIndices.Clear();
            narratedTake=program==FabDemoProgram.NarratedFlyover;
            var configured=ConfiguredShots;
            if(configured!=null)
                for(int i=0;i<configured.Count;i++)
                    if(configured[i]!=null && configured[i].enabled)
                    {
                        // An independent take: editing Inspector fields during Play affects the next take.
                        var copy=JsonUtility.FromJson<FabDemoShot>(JsonUtility.ToJson(configured[i]));
                        activeShots.Add(copy);sourceIndices.Add(i);
                    }
            if(activeShots.Count==0){Debug.LogWarning("[FAB DEMO] Enable at least one shot.",this);return;}
            savedCursorVisible=Cursor.visible;savedCursorLock=Cursor.lockState;
            try
            {
                if(!fab.TryBeginDemo(this,out savedState,out string error))
                {Debug.LogWarning("[FAB DEMO] "+error,this);return;}
                IsRunning=true;
                fabBounds=fab.DemoBounds;
                flight.BeginTake(fab.DemoOutputCamera,fabBounds,fab.DemoIsMapOverview,aerialCruiseSpeed,aerialPanSpeed);
                if(demoCamera==null)
                {
                    var cameraObject=new GameObject("CM_FAB_Cinematic_Demo");
                    cameraObject.transform.SetParent(transform,false);
                    cameraObject.SetActive(false);
                    demoCamera=cameraObject.AddComponent<CinemachineCamera>();
                }
                var priority=demoCamera.Priority;priority.Enabled=true;priority.Value=1000;demoCamera.Priority=priority;
                var lens=demoCamera.Lens;
                lens.NearClipPlane=fab.DemoOutputCamera.nearClipPlane;
                lens.FarClipPlane=fab.DemoOutputCamera.farClipPlane;
                lens.FieldOfView=fab.DemoOutputCamera.fieldOfView;demoCamera.Lens=lens;
                demoCamera.transform.SetPositionAndRotation(fab.DemoOutputCamera.transform.position,fab.DemoOutputCamera.transform.rotation);
                demoCamera.gameObject.SetActive(true);demoCamera.PreviousStateIsValid=false;
                savedInputs.Clear();
                foreach(var input in additionalInputBehaviours??Array.Empty<Behaviour>())
                {
                    if(input==null || input==this || input==fab || input is CinemachineBrain || input is CinemachineCamera)continue;
                    if(savedInputs.ContainsKey(input))continue;
                    savedInputs[input]=input.enabled;input.enabled=false;
                }
                Cursor.lockState=CursorLockMode.None;Cursor.visible=false;
                ElapsedSeconds=0;CompletedLoops=0;finishNextTick=false;
                lastVehicle=lastFault=null;
                EnterShot(0);
                startedAutomatically=true;
                Debug.Log("[FAB DEMO] Started "+activeShots.Count+" shots / "+TotalDuration.ToString("0.##")+"s / "+program+" / "+dataMode,this);
            }
            catch(Exception exception)
            {
                Debug.LogException(exception,this);StopDemo();
            }
        }

        [ContextMenu("Stop Demo / Restore Control")]
        public void StopDemo()
        {
            if(savedState==null && !IsRunning)return;
            try
            {
                if(demoCamera!=null)demoCamera.gameObject.SetActive(false);
                if(fab!=null)fab.EndDemo(this,savedState);
            }
            catch(Exception exception){Debug.LogException(exception,this);}
            finally
            {
                foreach(var pair in savedInputs)if(pair.Key!=null)pair.Key.enabled=pair.Value;
                savedInputs.Clear();
                Cursor.lockState=savedCursorLock;Cursor.visible=savedCursorVisible;
                savedState=null;IsRunning=false;CurrentShotIndex=-1;subject=null;UsingFallback=false;
            }
        }

        // FabBootstrap calls this after applying the current source poses, before rendering.
        internal void TickAfterSimulation()
        {
            if(!IsRunning)return;
            try
            {
                if(finishNextTick){StopDemo();return;}
                float dt=FrameDelta;
                float advanced=shotElapsed+dt;
                shotElapsed=Mathf.Min(SafeDuration(activeShots[activeIndex].duration),advanced);
                ElapsedSeconds+=dt;
                var shot=activeShots[activeIndex];
                if(!viewChanged && shotElapsed>=Mathf.Max(0,shot.viewChangeDelay))
                {fab.DemoSetView(shot.view,shot.hologramWaveSeconds);viewChanged=true;}
                ResolveSubject(shot,false);
                ApplyCamera(shot,dt);
                bool details=shot.showDetails && !UsingFallback && subject!=null && shotElapsed>=shot.detailsDelay;
                fab.DemoShowUi(shot.showHud,details,shot.uiFadeSeconds);
                Cursor.visible=false;
                fab.RenderDemoCamera();
                if(shotElapsed>=SafeDuration(shot.duration))
                {
                    float carry=Mathf.Max(0,advanced-SafeDuration(shot.duration));
                    if(activeIndex+1<activeShots.Count){EnterShot(activeIndex+1);shotElapsed=carry;}
                    else if(loop)
                    {
                        CompletedLoops++;ElapsedSeconds=0;
                        fab.RestartDemoReplay(this);
                        lastVehicle=lastFault=null;
                        EnterShot(0);shotElapsed=carry;ElapsedSeconds=carry;
                    }
                    else finishNextTick=true;
                }
            }
            catch(Exception exception){Debug.LogException(exception,this);StopDemo();}
        }

        private void EnterShot(int index)
        {
            activeIndex=index;CurrentShotIndex=sourceIndices[index];shotElapsed=transitionStarted=0;
            viewChanged=false;targetInitialized=false;fallbackWarning=false;UsingFallback=false;nextTargetAttempt=nextGroupAttempt=0;
            subject=null;
            var shot=activeShots[index];
            CaptureEntry();
            if(shot.kind==FabDemoShotKind.DashboardHandoff)
                flight.BeginLanding(entryPosition,entryRotation,entryFov);
            fab.DemoSetFilter(shot.filter);
            fab.DemoSetEntryView(shot.entryView);
            fab.DemoShowUi(shot.showHud,false,shot.uiFadeSeconds);
            fab.DemoClearSelection();
            if(shot.viewChangeDelay<=0){fab.DemoSetView(shot.view,shot.hologramWaveSeconds);viewChanged=true;}
            ResolveSubject(shot,true);
            Debug.Log("[FAB DEMO] Shot "+(index+1)+" / "+shot.name,this);
        }

        private void CaptureEntry()
        {
            entryPosition=fab.DemoOutputCamera.transform.position;
            entryRotation=fab.DemoOutputCamera.transform.rotation;
            entryFov=fab.DemoOutputCamera.fieldOfView;
        }

        private void ResolveSubject(FabDemoShot shot,bool force)
        {
            bool vehicle=shot.kind==FabDemoShotKind.OhtFollow || shot.kind==FabDemoShotKind.LogisticsFlow;
            bool fault=shot.kind==FabDemoShotKind.FaultFocus || shot.kind==FabDemoShotKind.EquipmentDetails;
            if(!vehicle && !fault)return;
            bool valid=vehicle?fab.IsDemoMoving(subject):fab.IsDemoFault(subject);
            if(!valid && (force || shotElapsed>=nextTargetAttempt))
            {
                nextTargetAttempt=shotElapsed+.5f;
                var previous=vehicle?lastVehicle:lastFault;
                var candidate=string.IsNullOrEmpty(shot.preferredTargetId) &&
                    (vehicle?fab.IsDemoMoving(previous):fab.IsDemoFault(previous))?previous:
                    narratedTake?fab.FindDemoTargetNear(vehicle,shot.preferredTargetId,flight.AimPoint):
                    fab.FindDemoTarget(vehicle,shot.preferredTargetId);
                if(subject!=candidate)
                {
                    subject=candidate;
                    CaptureEntry();transitionStarted=shotElapsed;
                    if(candidate!=null)
                    {
                        fab.DemoSetFilter(shot.filter);fab.DemoSelect(candidate);
                        if(vehicle)lastVehicle=candidate;else lastFault=candidate;
                    }
                    else fab.DemoClearSelection();
                }
                valid=candidate!=null;
            }
            if(valid && shot.kind==FabDemoShotKind.LogisticsFlow)
            {
                float radius=Mathf.Max(1,shot.logisticsRadius);
                int limit=Mathf.Clamp(shot.logisticsMaxVehicles,2,32);
                bool groupValid=fab.TryDemoLogistics(fab.DemoTargetPosition(subject),radius,limit,out groupBounds,out _);
                if(!groupValid && (force || shotElapsed>=nextGroupAttempt))
                {
                    nextGroupAttempt=shotElapsed+.5f;
                    var groupTarget=fab.FindDemoGroupTarget(radius,limit);
                    if(groupTarget!=null)
                    {
                        subject=lastVehicle=groupTarget;CaptureEntry();transitionStarted=shotElapsed;
                        fab.DemoSelect(subject);
                        groupValid=fab.TryDemoLogistics(fab.DemoTargetPosition(subject),radius,limit,out groupBounds,out _);
                    }
                }
                valid=groupValid;
            }
            bool fallback=!valid;
            if(fallback!=UsingFallback)
            {
                UsingFallback=fallback;CaptureEntry();transitionStarted=shotElapsed;
                if(fallback){fab.DemoSetFilter(FabDemoFilter.Normal);fab.DemoClearSelection();}
                else{fab.DemoSetFilter(shot.filter);fab.DemoSelect(subject);}
            }
            if(fallback && !fallbackWarning)
            {
                fallbackWarning=true;
                Debug.Log("[FAB DEMO] "+shot.name+": no valid "+(fault?"active fault":"moving OHT/group")+"; using FAB overview.",this);
            }
        }

        private void ApplyCamera(FabDemoShot shot,float dt)
        {
            float duration=SafeDuration(shot.duration);
            float travel=shot.travelSeconds>0?shot.travelSeconds:duration;
            float progress=Ease(shot,shotElapsed*Mathf.Max(.01f,shot.movementSpeed)/Mathf.Max(.01f,travel));
            Vector3 target=fabBounds.center;
            if(!UsingFallback && subject!=null)
                target=shot.kind==FabDemoShotKind.LogisticsFlow?groupBounds.center:fab.DemoTargetPosition(subject);
            if(!targetInitialized){trackedPosition=target;targetInitialized=true;}
            else trackedPosition=Vector3.Lerp(trackedPosition,target,1f-Mathf.Exp(-Mathf.Max(.1f,shot.trackingDamping)*dt));
            target=trackedPosition+shot.lookAtOffset;
            Vector3 from=shot.startPosition,to=shot.endPosition;
            FabDemoSpace space=shot.positionSpace;
            if(UsingFallback)
            {from=new Vector3(-.45f,.85f,-1.05f);to=new Vector3(-.30f,.90f,-1.10f);space=FabDemoSpace.FabRelative;target=fabBounds.center;}
            Vector3 position=ResolvePosition(Vector3.Lerp(from,to,progress),space,target);
            if(narratedTake && space!=FabDemoSpace.World)
            {
                Vector3 pivot=space==FabDemoSpace.TargetOffset?target:fabBounds.center;
                position=FabPresentationFlight.Arc(pivot,ResolvePosition(from,space,target),ResolvePosition(to,space,target),progress);
            }
            float fov=Mathf.Clamp(Mathf.Lerp(shot.startFov,shot.endFov,progress),10,100);
            if(UsingFallback)fov=49;
            if(!UsingFallback && shot.kind==FabDemoShotKind.LogisticsFlow && subject!=null)
            {
                Vector3 offset=position-target;
                float aspect=Mathf.Max(.5f,fab.DemoOutputCamera.aspect);
                float halfAngle=Mathf.Atan(Mathf.Tan(fov*.5f*Mathf.Deg2Rad)*Mathf.Min(1,aspect));
                float distance=(groupBounds.extents.magnitude+4f)/Mathf.Max(.05f,Mathf.Sin(halfAngle));
                position=target+offset.normalized*Mathf.Max(offset.magnitude,distance);
            }
            if(!UsingFallback && shot.kind!=FabDemoShotKind.DashboardHandoff)
            {
                Vector3 travelOffset=shot.trackingTravel*progress;
                position+=travelOffset;
                target+=travelOffset;
            }
            if(UsingFallback || (subject==null && shot.frameWholeFab && shot.lookAtSubject))
                position=FrameWholeFab(position,target,fov);
            Quaternion rotation=UsingFallback || shot.lookAtSubject?LookAt(position,target):
                Quaternion.Slerp(Quaternion.Euler(shot.startEuler),Quaternion.Euler(shot.endEuler),progress);
            if(shot.kind==FabDemoShotKind.DashboardHandoff)
            {
                Vector3 end=ResolvePosition(shot.endPosition,space,target);
                if(shot.frameWholeFab && shot.lookAtSubject)end=FrameWholeFab(end,target,shot.endFov);
                Quaternion endRotation=shot.lookAtSubject?LookAt(end,target):Quaternion.Euler(shot.endEuler);
                flight.Land(demoCamera,end,endRotation,shot.endFov,shot.matchOpeningOverview,
                    shotElapsed,Mathf.Min(duration,Mathf.Max(.05f,shot.transitionSeconds)),fabBounds);
                return;
            }
            if(narratedTake)
            {
                flight.Move(demoCamera,position,target,rotation,UsingFallback || shot.lookAtSubject,
                    fov,shot.transitionSeconds,dt);
                return;
            }
            float blend=Ease(shot,(shotElapsed-transitionStarted)/Mathf.Max(.05f,shot.transitionSeconds));
            demoCamera.transform.SetPositionAndRotation(Vector3.Lerp(entryPosition,position,blend),Quaternion.Slerp(entryRotation,rotation,blend));
            var lens=demoCamera.Lens;lens.FieldOfView=Mathf.Lerp(entryFov,fov,blend);demoCamera.Lens=lens;
        }

        private Vector3 ResolvePosition(Vector3 value,FabDemoSpace space,Vector3 target)
        {
            if(space==FabDemoSpace.World)return value;
            if(space==FabDemoSpace.TargetOffset)return target+value;
            Vector3 size=fabBounds.size;
            return fabBounds.center+Vector3.Scale(value,new Vector3(Mathf.Max(1,size.x),Mathf.Max(size.x,size.z,1),Mathf.Max(1,size.z)));
        }
        private Vector3 FrameWholeFab(Vector3 position,Vector3 target,float fov)
        {
            Vector3 forward=(target-position).normalized;
            Quaternion orientation=LookAt(position,target);
            Vector3 right=orientation*Vector3.right,up=orientation*Vector3.up;
            float vertical=Mathf.Tan(fov*.5f*Mathf.Deg2Rad)*.90f;
            float horizontal=vertical*Mathf.Max(.1f,fab.DemoOutputCamera.aspect);
            float distance=Vector3.Distance(position,target);
            Vector3 min=fabBounds.min,max=fabBounds.max;
            for(int i=0;i<8;i++)
            {
                Vector3 corner=new Vector3((i&1)==0?min.x:max.x,(i&2)==0?min.y:max.y,(i&4)==0?min.z:max.z)-target;
                float depth=Vector3.Dot(corner,forward);
                distance=Mathf.Max(distance,Mathf.Abs(Vector3.Dot(corner,right))/Mathf.Max(.01f,horizontal)-depth,
                    Mathf.Abs(Vector3.Dot(corner,up))/Mathf.Max(.01f,vertical)-depth);
            }
            return target-forward*distance;
        }
        private static Quaternion LookAt(Vector3 position,Vector3 target) =>
            (target-position).sqrMagnitude<.0001f?Quaternion.identity:Quaternion.LookRotation(target-position,Vector3.up);
        private static float Ease(FabDemoShot shot,float value)
        {
            value=Mathf.Clamp01(value);
            float result=shot.ease!=null && shot.ease.length>1?shot.ease.Evaluate(value):Mathf.SmoothStep(0,1,value);
            return float.IsNaN(result)||float.IsInfinity(result)?Mathf.SmoothStep(0,1,value):Mathf.Clamp01(result);
        }
        private static float SafeDuration(float value) => float.IsNaN(value)||float.IsInfinity(value)?5f:Mathf.Max(.1f,value);

        private void OnDisable(){StopDemo();}
        private void OnDestroy(){StopDemo();}
        private void OnApplicationQuit(){StopDemo();}
        private void OnApplicationFocus(bool focused){if(!focused && stopOnFocusLost)StopDemo();}
        private void OnApplicationPause(bool paused){if(paused)StopDemo();}

        private static bool StartPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current!=null && Keyboard.current.f10Key.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.F10);
#endif
        }
        private static bool EscapePressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current!=null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }

        public static List<FabDemoShot> CreatePresentationShots() => FabPresentationFlight.CreateShots();

        public static List<FabDemoShot> CreateDefaultShots() => new List<FabDemoShot>
        {
            new FabDemoShot{name="01 · FAB / white cleanroom",kind=FabDemoShotKind.Overview,duration=6,view=FabDemoView.Cleanroom},
            new FabDemoShot{name="02 · Radial hologram reveal",kind=FabDemoShotKind.HologramTransition,duration=5,
                startPosition=new Vector3(-.40f,.80f,-1.05f),endPosition=new Vector3(-.22f,.70f,-1.15f),view=FabDemoView.Hologram,viewChangeDelay=.4f},
            new FabDemoShot{name="03 · Moving OHT close follow",kind=FabDemoShotKind.OhtFollow,duration=6,
                positionSpace=FabDemoSpace.TargetOffset,startPosition=new Vector3(9,6,-12),endPosition=new Vector3(7,5,-10),
                startFov=48,endFov=44,filter=FabDemoFilter.OhtOnly},
            new FabDemoShot{name="04 · Logistics / moving fleet",kind=FabDemoShotKind.LogisticsFlow,duration=5,
                positionSpace=FabDemoSpace.TargetOffset,startPosition=new Vector3(28,36,-35),endPosition=new Vector3(36,44,-30),startFov=55,endFov=55},
            new FabDemoShot{name="05 · Observed equipment fault",kind=FabDemoShotKind.FaultFocus,duration=4,
                positionSpace=FabDemoSpace.TargetOffset,startPosition=new Vector3(14,10,-18),endPosition=new Vector3(11,8,-15),
                filter=FabDemoFilter.FaultFocus,view=FabDemoView.Hologram,startFov=48,endFov=46},
            new FabDemoShot{name="06 · Equipment inspector",kind=FabDemoShotKind.EquipmentDetails,duration=4,
                positionSpace=FabDemoSpace.TargetOffset,startPosition=new Vector3(11,8,-15),endPosition=new Vector3(14,8,-14),
                filter=FabDemoFilter.FaultFocus,showHud=true,showDetails=true,detailsDelay=.5f,startFov=46,endFov=48},
            new FabDemoShot{name="07 · Ascend / full FAB overview",kind=FabDemoShotKind.OverviewReturn,duration=5,
                startPosition=new Vector3(-.25f,.65f,-.90f),endPosition=new Vector3(-.30f,1.05f,-1.10f),transitionSeconds=3,startFov=49,endFov=52}
        };
    }
}
