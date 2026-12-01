using System;
using System.Collections.Generic;
using UnityEngine;

namespace OHTFab
{
    // Frame semantics taken from the verified source Replay engine: for a moving
    // segment the motion is split into directed rail parts, with time allocated
    // by the simulator's speed caps/sections. Reconstructs position analytically.
    public sealed class FabReplayEngine
    {
        private readonly FabLayout layout;
        private FabReplayData replay;
        private FabEventData events;
        private readonly Dictionary<string, List<MaintenanceRecord>> maintenanceByEquipment =
            new Dictionary<string, List<MaintenanceRecord>>();
        private readonly Dictionary<string, MaintenanceRecord> activeMaintenance =
            new Dictionary<string, MaintenanceRecord>();
        private readonly Dictionary<string,int> vehicleIndex = new Dictionary<string,int>();
        private readonly Dictionary<string,FabEquipment> equipmentIndex = new Dictionary<string,FabEquipment>();
        public FabReplayEngine(FabLayout layout, FabReplayData replay, FabEventData events)
            : this(layout, replay, events, false) {}

        internal FabReplayEngine(FabLayout layout, FabReplayData replay, FabEventData events, bool teamWindow)
        {
            if ((!teamWindow && layout.runId != replay.runId) || replay.runId != events.runId)
                throw new ArgumentException("Run ID mismatch; do not mix simulation runs.");
            this.layout = layout; this.replay = replay; this.events = events;
            for(int i=0;i<layout.vehicles.Length;i++)vehicleIndex.Add(layout.vehicles[i].id,i);
            foreach(var e in layout.equipment)equipmentIndex[e.id]=e;
            IndexMaintenance();
        }

        internal void ReplaceLiveWindow(FabReplayData trackData, FabEventData eventData)
        {
            if (trackData.runId != replay.runId || eventData.runId != replay.runId)
                throw new ArgumentException("Run ID mismatch.");
            replay = trackData;
            events = eventData;
            IndexMaintenance();
        }

        private void IndexMaintenance()
        {
            maintenanceByEquipment.Clear();
            foreach (var record in events.maintenance)
            {
                if (!maintenanceByEquipment.TryGetValue(record.id, out var records))
                    maintenanceByEquipment.Add(record.id, records = new List<MaintenanceRecord>());
                records.Add(record);
            }
        }

        internal IEnumerable<string> MaintenanceEquipmentIds => maintenanceByEquipment.Keys;

        public int VehicleCount => replay.vehicleTracks.Length;
        public FabEvent[] Events => events.events;
        public bool FindEquipment(string id, out FabEquipment result) => equipmentIndex.TryGetValue(id, out result);
        public bool FindVehicle(string id, out int index) => vehicleIndex.TryGetValue(id, out index);

        public VehicleSample Sample(int vehicleIndex, double timeUs)
        {
            var track = replay.vehicleTracks[vehicleIndex];
            var frames=track.frames;
            int lo=0,hi=frames.Length;
            while(lo<hi){int mid=(lo+hi)>>1;if(frames[mid].timeUs<=timeUs)lo=mid+1;else hi=mid;}
            TrackFrame frame=frames[Math.Max(0,lo-1)];
            int rail=frame.rail;
            double offset=frame.offsetUm;
            if(frame.motion!=null && frame.motion.parts!=null && frame.motion.parts.Length>0)
            {
                var m=frame.motion;
                double progress=m.paused ? m.progress0 : Math.Max(m.progress0, Math.Min(1.0,
                    m.progress0+(1-m.progress0)*(timeUs-m.startUs)/Math.Max(1,m.endUs-m.startUs)));
                if(progress>=1.0-1e-9)
                {
                    var last=m.parts[m.parts.Length-1];
                    rail=last.rail;offset=last.high;
                }
                else
                {
                    double total=0;
                    foreach(var p in m.parts)total+=p.seconds;
                    double remaining=progress*total;
                    foreach(var p in m.parts)
                    {
                        if(remaining<=p.seconds || p==m.parts[m.parts.Length-1])
                        {
                            rail=p.rail;offset=p.low+(p.high-p.low)*Math.Min(1,Math.Max(0,remaining/Math.Max(1e-9,p.seconds)));
                            break;
                        }
                        remaining-=p.seconds;
                    }
                }
            }
            FabRail railData=layout.rails[rail];
            FabNode start=layout.nodes[railData.a],end=layout.nodes[railData.b];
            float q=Mathf.Clamp01((float)(offset/Math.Max(1,railData.lengthUm)));
            Vector3 pos=new Vector3(Mathf.Lerp(start.x,end.x,q),5.7f,Mathf.Lerp(start.z,end.z,q));
            Vector3 direction=new Vector3(end.x-start.x,0,end.z-start.z).normalized;
            string status=frame.status;
            if(frame.poseUnavailable)status="unknown";
            else if(frame.faultCount>0)status="faulted";
            else if(frame.motion!=null && frame.motion.paused)status="blocked";
            else if(status=="moving" && frame.motion!=null && timeUs>=frame.motion.endUs)status="idle";
            return new VehicleSample{poseKnown=!frame.poseUnavailable,position=pos,heading=direction,railIndex=rail,status=status,task=frame.task,
                transfer=frame.transfer,lot=frame.lot,carrier=frame.carrier,port=frame.port,
                faultCount=frame.faultCount,infrastructureFaultCount=frame.infrastructureFaultCount};
        }

        public int DeliveredCount(double timeUs)
        {
            double[] times=events.completionTimes;int lo=0,hi=times.Length;
            while(lo<hi){int m=(lo+hi)>>1;if(times[m]<=timeUs)lo=m+1;else hi=m;}
            return lo;
        }
        public int EventCount(double timeUs)
        {
            var arr=events.events;int lo=0,hi=arr.Length;
            while(lo<hi){int m=(lo+hi)>>1;if(arr[m].timeUs<=timeUs)lo=m+1;else hi=m;}
            return lo;
        }
        internal MaintenanceRecord MaintenanceAt(string equipmentId, double timeUs)
        {
            if (!maintenanceByEquipment.TryGetValue(equipmentId, out var records)) return null;
            activeMaintenance.Clear();
            MaintenanceRecord recovered = null;
            foreach (var record in records)
            {
                if (record.timeUs > timeUs) break;
                string cause = string.IsNullOrEmpty(record.causeId) ? record.kind ?? "" : record.causeId;
                if (record.type == "maintenance_recovered")
                {
                    activeMaintenance.Remove(cause);
                    recovered = record;
                }
                else activeMaintenance[cause] = record;
            }

            MaintenanceRecord current = null;
            foreach (var record in activeMaintenance.Values)
            {
                if (current == null || MaintenancePriority(record) > MaintenancePriority(current) ||
                    (MaintenancePriority(record) == MaintenancePriority(current) && record.timeUs >= current.timeUs))
                    current = record;
            }
            return current ?? recovered;
        }

        private static int MaintenancePriority(MaintenanceRecord record)
        {
            if (record.type == "maintenance_pending") return 1;
            return IsFault(record) ? 3 : 2;
        }

        internal static bool IsFault(MaintenanceRecord record) =>
            record?.type == "maintenance_started" && (record.kind == "breakdown" || record.kind == "injected");

        public string MaintenanceStatus(string equipmentId, double timeUs) =>
            DescribeMaintenance(MaintenanceAt(equipmentId, timeUs));

        internal static string DescribeMaintenance(MaintenanceRecord record)
        {
            if (record == null) return "No observed maintenance";
            if (record.type == "maintenance_pending") return "MAINTENANCE PENDING";
            if (record.type == "maintenance_recovered") return "RECOVERED";
            if (IsFault(record)) return "FAULT MAINTENANCE: " + record.kind.ToUpperInvariant();
            return record.kind == "pm" ? "PREVENTIVE MAINTENANCE" :
                "MAINTENANCE: " + (record.kind ?? "UNKNOWN").ToUpperInvariant();
        }

        public bool MaintenanceActive(string equipmentId, double timeUs) =>
            MaintenanceAt(equipmentId, timeUs)?.type == "maintenance_started";

        public int MaintenanceCount(double timeUs)
        {
            int count = 0;
            foreach (string id in MaintenanceEquipmentIds)
                if (MaintenanceActive(id, timeUs)) count++;
            return count;
        }
    }
}
