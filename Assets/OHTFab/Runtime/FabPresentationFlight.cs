using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;

namespace OHTFab
{
    // The same rig carries momentum across narration cues, target changes and overview fallbacks.
    internal sealed class FabPresentationFlight
    {
        internal Vector3 AimPoint { get; private set; }
        private Vector3 positionVelocity, aimVelocity, angleVelocity;
        private float lensVelocity, cruiseSpeed, panSpeed;
        private bool openingIsWide;
        private Pose opening, landing;
        private float openingFov, landingFov, landingLensVelocity;
        private Vector3 landingVelocity, landingAngleVelocity;

        internal void BeginTake(Camera output, Bounds layout, bool mapView, float speed, float turnSpeed)
        {
            opening = new Pose(output.transform.position, output.transform.rotation);
            openingFov = output.fieldOfView;
            positionVelocity = aimVelocity = angleVelocity = Vector3.zero;
            lensVelocity = 0f;
            cruiseSpeed = Mathf.Max(1f, speed);
            panSpeed = Mathf.Max(1f, turnSpeed);
            AimPoint = CompositionCentre(opening, layout);
            Vector3 viewport = output.WorldToViewportPoint(layout.center);
            float widths = Vector3.Distance(opening.position, layout.center) / Mathf.Max(1f, layout.size.x, layout.size.z);
            openingIsWide = mapView && viewport.z > 0f && Mathf.Abs(viewport.x - .5f) < .25f &&
                Mathf.Abs(viewport.y - .5f) < .25f && widths >= .55f && widths <= 1.8f;
        }

        private static Vector3 CompositionCentre(Pose camera, Bounds layout)
        {
            Vector3 forward = camera.rotation * Vector3.forward;
            if (forward.y >= -.05f) return layout.center;
            float distance = (layout.center.y - camera.position.y) / forward.y;
            return distance > 0 ? camera.position + forward * distance : layout.center;
        }

        // Interpolate the bearing and height separately so a long pan describes an arc around the FAB.
        internal static Vector3 Arc(Vector3 centre, Vector3 from, Vector3 to, float t)
        {
            Vector3 a = from - centre, b = to - centre;
            float r0 = new Vector2(a.x, a.z).magnitude, r1 = new Vector2(b.x, b.z).magnitude;
            if (Mathf.Min(r0, r1) < .01f) return Vector3.Lerp(from, to, t);
            float heading = Mathf.LerpAngle(Mathf.Atan2(a.x, a.z) * Mathf.Rad2Deg,
                Mathf.Atan2(b.x, b.z) * Mathf.Rad2Deg, t) * Mathf.Deg2Rad;
            float radius = Mathf.Lerp(r0, r1, t);
            return centre + new Vector3(Mathf.Sin(heading) * radius, Mathf.Lerp(a.y, b.y, t), Mathf.Cos(heading) * radius);
        }

        internal void Move(CinemachineCamera camera, Vector3 destination, Vector3 aim, Quaternion authoredRotation,
            bool lookAt, float fieldOfView, float transitionSeconds, float dt)
        {
            if (dt <= 0f) return;
            float damping = Mathf.Max(.10f, transitionSeconds * .32f);
            Vector3 position = Vector3.SmoothDamp(camera.transform.position, destination, ref positionVelocity, damping, cruiseSpeed, dt);
            AimPoint = Vector3.SmoothDamp(AimPoint, aim, ref aimVelocity, damping, cruiseSpeed, dt);
            Vector3 direction = AimPoint - position;
            Quaternion rotation = lookAt && direction.sqrMagnitude > .001f
                ? Quaternion.LookRotation(direction, Vector3.up) : authoredRotation;
            Vector3 angles = camera.transform.eulerAngles, desired = rotation.eulerAngles;
            float headDamping = Mathf.Max(.18f, damping * .45f);
            for (int axis = 0; axis < 3; axis++)
            {
                float velocity = angleVelocity[axis];
                angles[axis] = Mathf.SmoothDampAngle(angles[axis], desired[axis], ref velocity, headDamping, panSpeed, dt);
                angleVelocity[axis] = velocity;
            }
            camera.transform.SetPositionAndRotation(position, Quaternion.Euler(angles));
            var lens = camera.Lens;
            lens.FieldOfView = Mathf.SmoothDamp(lens.FieldOfView, fieldOfView, ref lensVelocity, damping, 3f, dt);
            camera.Lens = lens;
        }

        internal void BeginLanding(Vector3 position, Quaternion rotation, float fov)
        {
            landing = new Pose(position, rotation);
            landingFov = fov;
            landingVelocity = positionVelocity;
            landingAngleVelocity = angleVelocity;
            landingLensVelocity = lensVelocity;
        }

        internal void Land(CinemachineCamera camera, Vector3 end, Quaternion rotation, float fov,
            bool matchOpening, float elapsed, float travel, Bounds layout)
        {
            if (matchOpening && openingIsWide)
            {
                end = opening.position;
                rotation = opening.rotation;
                fov = openingFov;
            }
            // Cubic Hermite with the incoming velocity and zero exit velocity. Hold the exact dashboard frame.
            float t = Mathf.Clamp01(elapsed / travel), remaining = 1f - t;
            float blend = t * t * (3f - 2f * t), tangent = travel * t * remaining * remaining;
            float blendRate = 6f * t * remaining / travel, tangentRate = remaining * (1f - 3f * t);
            Vector3 displacement = end - landing.position;
            Vector3 position = landing.position + displacement * blend + landingVelocity * tangent;
            positionVelocity = displacement * blendRate + landingVelocity * tangentRate;
            Vector3 angles = landing.rotation.eulerAngles, endAngles = rotation.eulerAngles;
            for (int axis = 0; axis < 3; axis++)
            {
                float change = Mathf.DeltaAngle(angles[axis], endAngles[axis]);
                angles[axis] += change * blend + landingAngleVelocity[axis] * tangent;
                angleVelocity[axis] = change * blendRate + landingAngleVelocity[axis] * tangentRate;
            }
            var orientation = Quaternion.Euler(angles);
            camera.transform.SetPositionAndRotation(position, t >= 1f ? rotation : orientation);
            AimPoint = CompositionCentre(new Pose(position, orientation), layout);
            aimVelocity = Vector3.zero;
            var lens = camera.Lens;
            lens.FieldOfView = Mathf.Clamp(landingFov + (fov - landingFov) * blend + landingLensVelocity * tangent, 10f, 100f);
            lensVelocity = (fov - landingFov) * blendRate + landingLensVelocity * tangentRate;
            camera.Lens = lens;
        }

        internal static List<FabDemoShot> CreateShots()
        {
            var result = new List<FabDemoShot>
            {
                new FabDemoShot {
                    name="디지털 트윈 · Kafka 이벤트 동기화", kind=FabDemoShotKind.HologramTransition, duration=25, transitionSeconds=7,
                    startPosition=new Vector3(-.035f,.59f,-.80f), endPosition=new Vector3(-.18f,.35f,-.80f),
                    lookAtOffset=new Vector3(-8,0,-23), trackingTravel=new Vector3(-27,0,0),
                    startFov=49, endFov=46, frameWholeFab=false, entryView=FabDemoView.Cleanroom,
                    view=FabDemoView.Hologram, viewChangeDelay=9, hologramWaveSeconds=5 },
                new FabDemoShot {
                    name="공장 규모 · 장축 가로 트래킹", kind=FabDemoShotKind.Overview, duration=15, transitionSeconds=4,
                    startPosition=new Vector3(-.27f,.35f,-.80f), endPosition=new Vector3(-.27f,.35f,-.80f),
                    lookAtOffset=new Vector3(-35,0,-23), trackingTravel=new Vector3(93,0,0),
                    startFov=46, endFov=46, frameWholeFab=false, view=FabDemoView.Hologram },
                new FabDemoShot {
                    name="투입·출하와 WIP · OHT 레일 추적", kind=FabDemoShotKind.OhtFollow, duration=30, transitionSeconds=4,
                    positionSpace=FabDemoSpace.TargetOffset, startPosition=new Vector3(-9,23,-29), endPosition=new Vector3(-5,12,-19),
                    startFov=45, endFov=40, trackingDamping=4, view=FabDemoView.Hologram },
                new FabDemoShot {
                    name="반송 흐름과 이상 장비 · 위치 확인", kind=FabDemoShotKind.FaultFocus, duration=20, transitionSeconds=6,
                    positionSpace=FabDemoSpace.TargetOffset, startPosition=new Vector3(9,26,-33), endPosition=new Vector3(10,14,-23),
                    lookAtOffset=new Vector3(-4,0,0), startFov=44, endFov=39, filter=FabDemoFilter.FaultFocus,
                    view=FabDemoView.Hologram, showHud=true, showDetails=true, detailsDelay=10, uiFadeSeconds=1.4f },
                new FabDemoShot {
                    name="대시보드 오버뷰 · 클린룸 복귀", kind=FabDemoShotKind.DashboardHandoff, duration=15, transitionSeconds=14,
                    endPosition=new Vector3(0,.64f,-.69f), endFov=49,
                    view=FabDemoView.Cleanroom, viewChangeDelay=7, hologramWaveSeconds=5, showHud=true, matchOpeningOverview=true }
            };
            foreach (var shot in result)
            {
                // Gentle easing with a through velocity. The rig also eases any change of target or direction.
                shot.ease = new AnimationCurve(new Keyframe(0,0,.65f,.65f), new Keyframe(1,1,.65f,.65f));
                if (!shot.showDetails) shot.uiFadeSeconds = 1.6f;
            }
            return result;
        }
    }
}
