using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Cinemachine;

namespace OHTFab
{
    // Narrow presentation adapter. The source engines and live feed never leave FabBootstrap.
    public sealed partial class FabBootstrap
    {
        private FabCinematicDemoController demoOwner;
        internal bool DemoOwnsInput => demoOwner!=null && demoOwner.IsRunning;
        internal bool DemoReady => isActiveAndEnabled && scene!=null && hud!=null && mainCamera!=null;
        internal Camera DemoOutputCamera => mainCamera;
        internal bool DemoIsMapOverview => selected==null && !overviewFromFocus;
        internal Vector3 DemoSelectedPosition => selected!=null?TargetPosition():DemoBounds.center;
        internal bool DemoHasLiveSource => liveFeed!=null || liveStartError || FabWebInterop.UsesTeamLayout;
        private bool DemoHasObservedSource => !DemoHasLiveSource || (ShowingLive && !liveFeed.Unavailable);
        private float? demoReplayCue;
        private double demoPreviousFrameUs=double.NaN;
        private bool demoFrameAdvancing;
        private int demoInputReleasedFrame=-1;

        private Action UserAction(Action action) => ()=>{if(!DemoOwnsInput && demoInputReleasedFrame!=Time.frameCount)action();};

        internal void ObserveDemoClock()
        {
            double now=FrameTimeUs;
            demoFrameAdvancing=!double.IsNaN(demoPreviousFrameUs) && now>demoPreviousFrameUs+1d;
            demoPreviousFrameUs=now;
        }

        internal Bounds DemoBounds
        {
            get
            {
                var bounds=new Bounds(scene.root.TransformPoint(new Vector3(layout.nodes[0].x,0,layout.nodes[0].z)),Vector3.zero);
                foreach(var node in layout.nodes)
                    bounds.Encapsulate(scene.root.TransformPoint(new Vector3(node.x,0,node.z)));
                foreach(var equipment in scene.equipment)bounds.Encapsulate(equipment.visual.bounds);
                return bounds;
            }
        }

        private sealed class DemoSnapshot
        {
            internal FabSelectable selected;
            internal bool fault,oht,holo,changing,toHolo,overviewFromFocus;
            internal float waveElapsed,waveSeconds,overviewYaw,overviewPitch,overviewDistance,mapYaw,mapPitch;
            internal float focusYaw,focusPitch,focusDistance,time,speed;
            internal bool playing,controlledReplay,restoreReplayTime;
            internal Vector3 overviewTarget;
            internal FrozenWave[] waves;
            internal LensSettings overviewLens,focusLens;
            internal int overviewPriority,focusPriority;
            internal bool overviewPriorityEnabled,focusPriorityEnabled;
            internal Vector3 overviewPosition,focusPosition;
            internal Quaternion overviewRotation,focusRotation;
            internal CinemachineBrain brain;
            internal CinemachineBrain.UpdateMethods updateMethod;
            internal CinemachineBrain.BrainUpdateMethods blendUpdateMethod;
            internal CinemachineBlendDefinition blend;
            internal CinemachineBlenderSettings customBlends;
            internal bool ignoreTimeScale;
            internal FabHud.PresentationState ui;
            internal float ohtScale,ohtFrom,ohtTarget,ohtElapsed;
            internal bool ohtAnimating;
            internal readonly Dictionary<string,float> raisedAnimations=new Dictionary<string,float>();
            internal Color background;
        }

        internal bool TryBeginDemo(FabCinematicDemoController owner,out object saved,out string error)
        {
            saved=null;error=null;
            if(!DemoReady || demoOwner!=null){error="FAB is not ready or another demo owns the camera.";return false;}
            if(owner.dataMode==FabDemoDataMode.RecordedReplay && DemoHasLiveSource)
            {
                error="Recorded Replay requires the existing Replay source. Select Replay first; the live feed was left running.";
                return false;
            }
            var brain=mainCamera.GetComponent<CinemachineBrain>();
            if(brain==null || !brain.isActiveAndEnabled){error="The FAB CinemachineBrain must be enabled.";return false;}
            var replayCue=owner.ReplayCue(DemoHasLiveSource);
            var state=new DemoSnapshot
            {
                selected=selected,fault=faultFocusMode,oht=ohtOnlyMode,holo=holoMode,changing=changing,toHolo=waveToHolo,
                waveElapsed=waveElapsed,waveSeconds=hologramWaveSeconds,waves=frozenWaves.ToArray(),
                overviewYaw=overviewYaw,overviewPitch=overviewPitch,overviewDistance=overviewDistance,
                overviewTarget=overviewTarget,overviewFromFocus=overviewFromFocus,mapYaw=mapYaw,mapPitch=mapPitch,
                focusYaw=focusYaw,focusPitch=focusPitch,focusDistance=focusDistance,
                overviewLens=overviewCamera.Lens,focusLens=focusCamera.Lens,
                overviewPriority=overviewCamera.Priority.Value,focusPriority=focusCamera.Priority.Value,
                overviewPriorityEnabled=overviewCamera.Priority.Enabled,focusPriorityEnabled=focusCamera.Priority.Enabled,
                overviewPosition=overviewCamera.transform.position,overviewRotation=overviewCamera.transform.rotation,
                focusPosition=focusCamera.transform.position,focusRotation=focusCamera.transform.rotation,
                time=timeSeconds,speed=playbackSpeed,playing=playing,
                controlledReplay=!DemoHasLiveSource && owner.playRecordedSource,
                restoreReplayTime=replayCue.HasValue,
                brain=brain,updateMethod=brain.UpdateMethod,blendUpdateMethod=brain.BlendUpdateMethod,
                blend=brain.DefaultBlend,customBlends=brain.CustomBlends,ignoreTimeScale=brain.IgnoreTimeScale,
                ui=hud.CapturePresentation(),background=mainCamera.backgroundColor,
                ohtScale=ohtCurrentScale,ohtFrom=ohtScaleFrom,ohtTarget=ohtScaleTarget,
                ohtElapsed=ohtScaleElapsed,ohtAnimating=ohtScaleAnimating
            };
            foreach(var pair in raisedFaults)state.raisedAnimations[pair.Key]=pair.Value.animation;
            saved=state;
            demoOwner=owner;
            demoReplayCue=replayCue;
            pointerStartedInMap=pointerDragging=false;
            brain.UpdateMethod=CinemachineBrain.UpdateMethods.ManualUpdate;
            brain.BlendUpdateMethod=CinemachineBrain.BrainUpdateMethods.LateUpdate;
            brain.IgnoreTimeScale=true;
            brain.DefaultBlend=new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut,0);
            brain.CustomBlends=null;
            brain.ActiveBlend=null;
            hud.SetDemoPresentation(false,false,.5f);
            if(state.controlledReplay)
            {
                playbackSpeed=Mathf.Max(.01f,owner.recordedPlaybackSpeed);
                playing=true;
            }
            if(state.restoreReplayTime)RestartDemoReplay(owner);
            return true;
        }

        internal void RestartDemoReplay(FabCinematicDemoController owner)
        {
            if(owner!=demoOwner || DemoHasLiveSource || !demoReplayCue.HasValue)return;
            Seek(Mathf.Clamp(demoReplayCue.Value,0,layout.durationSeconds));
            playing=true;
            playbackSpeed=Mathf.Max(.01f,owner.recordedPlaybackSpeed);
            demoPreviousFrameUs=FrameTimeUs;
        }

        internal void RenderDemoCamera()
        {
            if(!DemoOwnsInput)return;
            var brain=mainCamera.GetComponent<CinemachineBrain>();
            brain.ManualUpdate();
        }

        internal void EndDemo(FabCinematicDemoController owner,object saved)
        {
            if(demoOwner!=owner || !(saved is DemoSnapshot state))return;
            try
            {
                if(state.controlledReplay || state.restoreReplayTime)
                {
                    if(!DemoHasLiveSource)
                    {
                        if(state.restoreReplayTime)timeSeconds=state.time;
                        playbackSpeed=state.speed;playing=state.playing;
                    }
                }
                RemoveRaisedFaults();
                selected=null;
                faultFocusMode=state.fault;ohtOnlyMode=state.oht;
                holoMode=state.holo;changing=state.changing;waveToHolo=state.toHolo;
                waveElapsed=state.waveElapsed;hologramWaveSeconds=state.waveSeconds;
                frozenWaves.Clear();frozenWaves.AddRange(state.waves);
                RefreshEquipmentFaults();RefreshFaultTargets();ApplyModeVisibility();
                foreach(var pair in state.raisedAnimations)
                    if(raisedFaults.TryGetValue(pair.Key,out var raised))raised.animation=pair.Value;
                AnimateRaisedFaults(0);
                ohtCurrentScale=state.ohtScale;ohtScaleFrom=state.ohtFrom;ohtScaleTarget=state.ohtTarget;
                ohtScaleElapsed=state.ohtElapsed;ohtScaleAnimating=state.ohtAnimating;
                foreach(var vehicle in scene.vehicles)vehicle.transform.localScale=FabSceneBuilder.VehicleSize*ohtCurrentScale;
                UpdateVehicles();
                selected=state.selected;
                if(selected!=null && (!selected.gameObject.activeInHierarchy ||
                    (state.fault && !IsDemoFault(selected))))selected=null;
                if(selected!=null && state.fault)faultIndex=faultTargets.IndexOf(selected);
                overviewYaw=state.overviewYaw;overviewPitch=state.overviewPitch;overviewDistance=state.overviewDistance;
                overviewTarget=state.overviewTarget;overviewFromFocus=state.overviewFromFocus;
                mapYaw=state.mapYaw;mapPitch=state.mapPitch;
                focusYaw=state.focusYaw;focusPitch=state.focusPitch;focusDistance=state.focusDistance;
                overviewCamera.Lens=state.overviewLens;focusCamera.Lens=state.focusLens;
                overviewCamera.transform.SetPositionAndRotation(state.overviewPosition,state.overviewRotation);
                focusCamera.transform.SetPositionAndRotation(state.focusPosition,state.focusRotation);
                if(selected!=null)UpdateFocusCamera();else UpdateOverviewCamera();
                var op=overviewCamera.Priority;op.Enabled=state.overviewPriorityEnabled;op.Value=state.overviewPriority;overviewCamera.Priority=op;
                var fp=focusCamera.Priority;fp.Enabled=state.focusPriorityEnabled;fp.Value=state.focusPriority;focusCamera.Priority=fp;
                overviewCamera.PreviousStateIsValid=focusCamera.PreviousStateIsValid=false;
                SetShaderGlobals();UpdateHud();UpdateSelectionVisual();
                hud.RestorePresentation(state.ui);
                if(selected==null)hud.SetSelectionPanelVisible(false);
                mainCamera.backgroundColor=state.background;
                state.brain.ActiveBlend=null;
                state.brain.ManualUpdate(); // ESC returns on this frame, with no leftover demo blend.
            }
            finally
            {
                if(state.brain!=null)
                {
                    state.brain.DefaultBlend=state.blend;state.brain.CustomBlends=state.customBlends;
                    state.brain.UpdateMethod=state.updateMethod;state.brain.BlendUpdateMethod=state.blendUpdateMethod;
                    state.brain.IgnoreTimeScale=state.ignoreTimeScale;
                }
                pointerStartedInMap=pointerDragging=false;
                demoInputReleasedFrame=Time.frameCount;
                demoReplayCue=null;
                demoOwner=null;
            }
        }

        internal void DemoSetEntryView(FabDemoView view)
        {
            if(view==FabDemoView.Keep)return;
            changing=false;
            holoMode=waveToHolo=view==FabDemoView.Hologram;
            waveElapsed=0;
            frozenWaves.Clear();
            mainCamera.backgroundColor=holoMode?new Color(.006f,.014f,.035f):CleanroomBackdrop;
            SetShaderGlobals();
            UpdateHud();
        }

        internal void DemoSetView(FabDemoView view,float seconds)
        {
            if(view==FabDemoView.Keep)return;
            bool desired=view==FabDemoView.Hologram;
            hologramWaveSeconds=Mathf.Max(.1f,seconds);
            if((changing?waveToHolo:holoMode)!=desired)ToggleMode();
        }

        internal void DemoSetFilter(FabDemoFilter filter)
        {
            if(faultFocusMode && filter!=FabDemoFilter.FaultFocus)ToggleFaultFocus();
            if(ohtOnlyMode && filter!=FabDemoFilter.OhtOnly)ToggleOhtOnly();
            if(filter==FabDemoFilter.FaultFocus && !faultFocusMode)ToggleFaultFocus();
            if(filter==FabDemoFilter.OhtOnly && !ohtOnlyMode)ToggleOhtOnly();
            UpdateVehicles(); // ApplyModeVisibility must not reveal unobserved live vehicles.
        }

        internal void DemoClearSelection()
        {
            DeselectKeepingView();UpdateHud();
        }

        internal void DemoSelect(FabSelectable target)
        {
            if(target==null){DemoClearSelection();return;}
            Focus(target); // Reuses the existing fault proxy, outline, inspector and event provenance.
        }

        internal void DemoShowUi(bool showHud,bool showDetails,float fadeSeconds)
        {
            hud.SetDemoPresentation(showHud,showDetails,fadeSeconds);
            hud.SetSelectionPanelVisible(showDetails && selected!=null);
        }

        internal bool IsDemoMoving(FabSelectable target)
        {
            if(target==null || !target.vehicle || !target.gameObject.activeInHierarchy || !demoFrameAdvancing || !DemoHasObservedSource)return false;
            var sample=FrameEngine.Sample(target.index,FrameTimeUs);
            if(!sample.poseKnown || sample.status!="moving")return false;
            var before=FrameEngine.Sample(target.index,Math.Max(0,FrameTimeUs-100000d));
            return before.poseKnown && (sample.position-before.position).sqrMagnitude>.000004f;
        }

        internal bool IsDemoFault(FabSelectable target) => target!=null && !target.vehicle && DemoHasObservedSource &&
            target.gameObject.activeInHierarchy && FabReplayEngine.IsFault(FrameEngine.MaintenanceAt(target.id,FrameTimeUs));

        internal FabSelectable FindDemoTarget(bool vehicle,string preferredId) => FindDemoTargetNear(vehicle,preferredId,null);

        internal FabSelectable FindDemoTargetNear(bool vehicle,string preferredId,Vector3? near)
        {
            if(!string.IsNullOrEmpty(preferredId) && searchable.TryGetValue(preferredId,out var preferred) &&
                (vehicle?IsDemoMoving(preferred):IsDemoFault(preferred)))return preferred;
            FabSelectable best=null;
            float bestDistance=float.PositiveInfinity;
            foreach(var candidate in vehicle?scene.vehicles:scene.equipment)
            {
                if(!(vehicle?IsDemoMoving(candidate):IsDemoFault(candidate)))continue;
                float distance=near.HasValue?(candidate.transform.position-near.Value).sqrMagnitude:0f;
                if(best==null || distance<bestDistance || (distance==bestDistance && string.CompareOrdinal(candidate.id,best.id)<0))
                {best=candidate;bestDistance=distance;}
            }
            return best;
        }

        internal Vector3 DemoTargetPosition(FabSelectable target)
        {
            if(target!=null && faultFocusMode && raisedFaults.TryGetValue(target.id,out var raised))
                return raised.gameObject.transform.position;
            if(target==null)return DemoBounds.center;
            return target.transform.position+(target.vehicle?Vector3.zero:Vector3.up*target.approximateHeight*.55f);
        }

        internal bool TryDemoLogistics(Vector3 anchor,float radius,int limit,out Bounds bounds,out int count)
        {
            bounds=new Bounds(anchor,Vector3.zero);count=0;
            foreach(var vehicle in scene.vehicles)
            {
                if(!IsDemoMoving(vehicle) || (vehicle.transform.position-anchor).sqrMagnitude>radius*radius)continue;
                if(count==0)bounds=new Bounds(vehicle.transform.position,Vector3.zero);
                else bounds.Encapsulate(vehicle.transform.position);
                if(++count>=limit)break;
            }
            return count>=2;
        }

        private readonly List<FabSelectable> demoMovingCandidates=new List<FabSelectable>(200);
        internal FabSelectable FindDemoGroupTarget(float radius,int limit)
        {
            demoMovingCandidates.Clear();
            foreach(var vehicle in scene.vehicles)if(IsDemoMoving(vehicle))demoMovingCandidates.Add(vehicle);
            FabSelectable best=null;int bestCount=1;
            foreach(var candidate in demoMovingCandidates)
            {
                int count=0;
                foreach(var other in demoMovingCandidates)
                    if((candidate.transform.position-other.transform.position).sqrMagnitude<=radius*radius && ++count>=limit)break;
                if(count>bestCount || (count==bestCount && best!=null && string.CompareOrdinal(candidate.id,best.id)<0))
                {best=candidate;bestCount=count;}
            }
            return best;
        }
    }
}
