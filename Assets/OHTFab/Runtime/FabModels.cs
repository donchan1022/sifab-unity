using System;
using UnityEngine;

namespace OHTFab
{
    // The JSON files are source-derived, not mocked. Generated from the verified
    // OHT Observatory v0.4 Replay + 2026-11-02 simulator input files.
    [Serializable] public sealed class FabLayout
    {
        public string runId, sourceCommit, sourceMode, topologySha;
        public float durationSeconds, centerX, centerZ;
        public FabNode[] nodes;
        public FabRail[] rails;
        public FabEquipment[] equipment;
        public FabVehicle[] vehicles;
    }
    [Serializable] public sealed class FabNode { public string id; public float x,z; }
    [Serializable] public sealed class FabRail { public string id, bay; public int a,b; public float lengthUm; public bool interbay; }
    [Serializable] public sealed class FabEquipment { public string id, kind, area, group, bay; public float x,z,w,d; }
    [Serializable] public sealed class FabVehicle { public string id, carrier; public int rail; public float offsetUm; }
    [Serializable] public sealed class FabReplayData { public string runId; public float durationSeconds; public VehicleTrack[] vehicleTracks; }
    [Serializable] public sealed class VehicleTrack { public string id; public TrackFrame[] frames; }
    [Serializable] public sealed class TrackFrame
    {
        public double timeUs, offsetUm;
        public long sequence;
        public int rail,faultCount,infrastructureFaultCount;
        public bool poseUnavailable;
        public string status, task, transfer, lot, carrier, port;
        public TrackMotion motion;
    }
    [Serializable] public sealed class TrackMotion
    {
        public double startUs,endUs,progress0;
        public bool paused;
        public MotionPart[] parts;
    }
    [Serializable] public sealed class MotionPart { public int rail; public double low,high,seconds; }
    [Serializable] public sealed class FabEventData
    {
        public string runId, sourceCommit;
        public float durationSeconds;
        public FabEvent[] events;
        public MaintenanceRecord[] maintenance;
        public double[] completionTimes;
    }
    [Serializable] public sealed class FabEvent
    {
        public double timeUs;
        public long sequence;
        public string eventId,type,target,lot,transfer,kind;
    }
    [Serializable] public sealed class MaintenanceRecord
    {
        public double timeUs;
        public string type,id,kind,causeId,eventId;
    }

    public struct VehicleSample
    {
        public bool poseKnown;
        public Vector3 position;
        public Vector3 heading;
        public int railIndex;
        public string status, task, transfer, lot, carrier, port;
        public int faultCount, infrastructureFaultCount;
    }
}
