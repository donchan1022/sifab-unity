using System.Collections.Generic;
using UnityEngine;
using Unity.Cinemachine;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace OHTPrototype
{
    // The demo objects only exist while Play Mode is active.
    // Real simulator topology/events are intentionally NOT connected in v0.1.
    public sealed class OHTPrototype : MonoBehaviour
    {
        private enum HoloRole { Equipment = 0, Floor = 1, Wall = 2 }
        [Header("Demo settings")]
        [SerializeField] private int rows = 4;
        [SerializeField] private int columns = 4;
        [SerializeField] private float waveSeconds = 2.4f;
        [SerializeField] private float cameraBlendSeconds = 1.4f;

        private readonly List<DemoEquipment> equipment = new List<DemoEquipment>();
        private Transform runtimeRoot;
        private Material material;
        private Camera mainCamera;
        private CinemachineCamera overviewCamera;
        private CinemachineCamera focusCamera;
        private DemoEquipment selected;

        private bool holoMode;
        private bool changing;
        private bool toHolo;
        private float waveElapsed;
        private float orbitYaw = 38f;
        private float orbitPitch = 24f;
        private float orbitDistance = 10f;
        private float maxWaveDistance = 40f;
        private GameObject demoVehicle;

        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int AlertColor = Shader.PropertyToID("_AlertColor");
        private static readonly int AlertStrength = Shader.PropertyToID("_AlertStrength");
        private static readonly int HoloRoleId = Shader.PropertyToID("_HoloRole");
        private static readonly int HoloMode = Shader.PropertyToID("_OHT_HoloMode");
        private static readonly int WaveActive = Shader.PropertyToID("_OHT_WaveActive");
        private static readonly int WaveToHolo = Shader.PropertyToID("_OHT_WaveToHolo");
        private static readonly int WaveRadius = Shader.PropertyToID("_OHT_WaveRadius");
        private static readonly int WaveOrigin = Shader.PropertyToID("_OHT_WaveOrigin");

        private void Start()
        {
            Shader shader = Shader.Find("OHTPrototype/RadialHologram");
            if (shader == null)
            {
                Debug.LogError("OHT Prototype: RadialHologram.shader not found. Check the imported Shaders folder.");
                enabled = false;
                return;
            }
            material = new Material(shader) { name = "OHT Demo Shared Material" };
            runtimeRoot = new GameObject("OHT-DEMO-RUNTIME (Play Mode only)").transform;
            BuildFactory();
            SetupCameras();
            SetShaderGlobals();
        }

        private void OnDestroy()
        {
            Shader.SetGlobalFloat(HoloMode, 0);
            Shader.SetGlobalFloat(WaveActive, 0);
            if (material != null) Destroy(material);
        }

        private GameObject Block(string label, Vector3 position, Vector3 size, Color color, Transform parent, HoloRole role = HoloRole.Equipment)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = label;
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.localScale = size;
            Renderer renderer = go.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            MaterialPropertyBlock block = new MaterialPropertyBlock();
            block.SetColor(BaseColor, color);
            block.SetColor(AlertColor, new Color(1f, 0.07f, 0.11f));
            block.SetFloat(AlertStrength, 0f);
            block.SetFloat(HoloRoleId, (float)role);
            renderer.SetPropertyBlock(block);
            // Decorative walls must never block equipment clicks after becoming invisible.
            if (role == HoloRole.Wall)
            {
                Collider wallCollider = go.GetComponent<Collider>();
                if (wallCollider != null) wallCollider.enabled = false;
            }
            return go;
        }

        private void BuildFactory()
        {
            Color white = new Color(0.89f, 0.94f, 0.97f);
            Color gray = new Color(0.68f, 0.78f, 0.84f);
            Color dark = new Color(0.46f, 0.58f, 0.66f);
            Block("Cleanroom floor", new Vector3(0, -0.15f, 0), new Vector3(52, 0.3f, 38), new Color(.87f, .91f, .94f), runtimeRoot, HoloRole.Floor);
            Block("Back wall", new Vector3(0, 5f, 19), new Vector3(52f, 10f, .25f), white, runtimeRoot, HoloRole.Wall);
            Block("Left wall", new Vector3(-26, 5, 0), new Vector3(.25f, 10, 38), white, runtimeRoot, HoloRole.Wall);
            Block("Right wall", new Vector3(26, 5, 0), new Vector3(.25f, 10, 38), white, runtimeRoot, HoloRole.Wall);

            // These box rails are placeholders. They are not the production topology.
            Block("Demo rail A", new Vector3(0, 6.7f, 0), new Vector3(.65f, .23f, 35), dark, runtimeRoot);
            Block("Demo rail B", new Vector3(0, 6.7f, 0), new Vector3(46, .23f, .65f), dark, runtimeRoot);
            for (int z = -12; z <= 12; z += 12)
            {
                Block("Rail support", new Vector3(0, 7.7f, z), new Vector3(.18f, 2f, .18f), gray, runtimeRoot);
            }

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    float x = c < columns / 2 ? -19.5f + c * 9f : 10.5f + (c - columns / 2) * 9f;
                    float z = -12f + r * 8f;
                    GameObject root = new GameObject($"Equipment_{r * columns + c + 1:000}");
                    root.transform.SetParent(runtimeRoot, false);
                    root.transform.position = new Vector3(x, 0, z);
                    DemoEquipment proxy = root.AddComponent<DemoEquipment>();
                    proxy.EquipmentId = root.name;
                    GameObject visual = Block("Visual (replace with Blender model later)", new Vector3(x, 2.0f, z), new Vector3(6.2f, 4f, 4.8f), white, root.transform);
                    Block("Front control panel", new Vector3(x, 2.7f, z - 2.43f), new Vector3(2.1f, 1.2f, .08f), gray, root.transform);
                    Block("Load port placeholder", new Vector3(x, 1.2f, z - 2.9f), new Vector3(2.4f, .45f, .95f), dark, root.transform);
                    proxy.Visual = visual.GetComponent<Renderer>();
                    proxy.FocusTarget = new Vector3(x, 2.0f, z);
                    equipment.Add(proxy);
                }
            }

            // Arbitrary demo fault; not from the simulator.
            if (equipment.Count >= 7)
            {
                DemoEquipment faulty = equipment[6];
                var mpb = new MaterialPropertyBlock();
                faulty.Visual.GetPropertyBlock(mpb);
                mpb.SetFloat(AlertStrength, 1f);
                faulty.Visual.SetPropertyBlock(mpb);
                faulty.IsDemoFault = true;
            }

            demoVehicle = Block("DEMO OHT (not simulator data)", new Vector3(0, 6.25f, -12), new Vector3(1.6f, .85f, 2.4f), new Color(.16f, .64f, .8f), runtimeRoot);
            Block("Demo FOUP fixed on vehicle", new Vector3(0, 5.45f, -12), new Vector3(.9f, .7f, .9f), gray, demoVehicle.transform);
        }

        private void SetupCameras()
        {
            mainCamera = Camera.main;
            if (mainCamera == null)
            {
                Debug.LogError("OHT Prototype: Please keep the default Main Camera in SampleScene.");
                enabled = false;
                return;
            }
            mainCamera.clearFlags = CameraClearFlags.SolidColor;
            mainCamera.backgroundColor = new Color(.82f, .91f, .96f);
            CinemachineBrain brain = mainCamera.GetComponent<CinemachineBrain>();
            if (brain == null) brain = mainCamera.gameObject.AddComponent<CinemachineBrain>();
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, cameraBlendSeconds);
            overviewCamera = new GameObject("CM_Overview").AddComponent<CinemachineCamera>();
            focusCamera = new GameObject("CM_EquipmentFocus").AddComponent<CinemachineCamera>();
            overviewCamera.transform.SetParent(runtimeRoot, false);
            focusCamera.transform.SetParent(runtimeRoot, false);
            overviewCamera.transform.position = new Vector3(39, 51, -52);
            overviewCamera.transform.rotation = Quaternion.LookRotation(new Vector3(0, 1.5f, 0) - overviewCamera.transform.position);
            focusCamera.transform.position = new Vector3(0, 8, -10);
            focusCamera.transform.rotation = Quaternion.LookRotation(new Vector3(0, 2, 0) - focusCamera.transform.position);
            SetCameraPriority(overviewCamera, 20);
            SetCameraPriority(focusCamera, 10);
        }

        private static void SetCameraPriority(CinemachineCamera cam, int priority)
        {
            if (cam == null) return;
            var p = cam.Priority;
            p.Enabled = true;
            p.Value = priority;
            cam.Priority = p;
        }

        private void Update()
        {
            UpdateWave();
            if (demoVehicle != null)
            {
                // Explicitly fake animation for v0.1 visual checking.
                float z = Mathf.PingPong(Time.time * 3.5f, 25f) - 12.5f;
                demoVehicle.transform.position = new Vector3(0, 6.25f, z);
            }
            UpdateInput();
            if (selected != null && focusCamera != null) UpdateFocusCamera();
            if (mainCamera != null)
            {
                Color a = new Color(.82f, .91f, .96f);
                Color b = new Color(.025f, .06f, .14f);
                mainCamera.backgroundColor = Color.Lerp(mainCamera.backgroundColor, holoMode || (changing && toHolo) ? b : a, Time.deltaTime * 1.8f);
            }
        }

        private void SetShaderGlobals()
        {
            Shader.SetGlobalFloat(HoloMode, holoMode ? 1f : 0f);
            Shader.SetGlobalFloat(WaveActive, changing ? 1f : 0f);
            Shader.SetGlobalFloat(WaveToHolo, toHolo ? 1f : 0f);
            Shader.SetGlobalFloat(WaveRadius, maxWaveDistance * Mathf.Clamp01(waveElapsed / Mathf.Max(.1f, waveSeconds)));
            Shader.SetGlobalVector(WaveOrigin, new Vector4(0, 0, 0, 0));
        }

        private void UpdateWave()
        {
            if (changing)
            {
                waveElapsed += Time.deltaTime;
                if (waveElapsed >= waveSeconds)
                {
                    changing = false;
                    holoMode = toHolo;
                }
            }
            SetShaderGlobals();
        }

        private void ToggleMode()
        {
            if (changing) return;
            toHolo = !holoMode;
            changing = true;
            waveElapsed = 0f;
        }

        private void UpdateInput()
        {
            if (mainCamera == null) return;
            Vector2 mouse = MousePosition();
            if (LeftClick() && !(mouse.x < 290 && mouse.y > Screen.height - 195))
            {
                Ray ray = mainCamera.ScreenPointToRay(mouse);
                if (Physics.Raycast(ray, out RaycastHit hit, 200f))
                {
                    DemoEquipment found = hit.collider.GetComponentInParent<DemoEquipment>();
                    if (found != null) Select(found);
                }
            }
            if (selected != null)
            {
                if (RightDrag())
                {
                    Vector2 delta = MouseDelta();
                    orbitYaw += delta.x * .26f;
                    orbitPitch = Mathf.Clamp(orbitPitch - delta.y * .26f, 8f, 80f);
                }
                float scroll = ScrollY();
                if (Mathf.Abs(scroll) > .01f) orbitDistance = Mathf.Clamp(orbitDistance - scroll * .014f, 5.5f, 22f);
                if (EscapePressed()) ReturnOverview();
            }
        }

        private void Select(DemoEquipment target)
        {
            selected = target;
            orbitYaw = 38f;
            orbitPitch = 24f;
            orbitDistance = 11f;
            SetCameraPriority(overviewCamera, 10);
            SetCameraPriority(focusCamera, 20);
            // Keep other equipment visible, but dim them in focus mode.
            foreach (DemoEquipment e in equipment)
                e.SetDimmed(e != selected);
        }

        private void ReturnOverview()
        {
            selected = null;
            SetCameraPriority(overviewCamera, 20);
            SetCameraPriority(focusCamera, 10);
            foreach (DemoEquipment e in equipment) e.SetDimmed(false);
        }

        private void UpdateFocusCamera()
        {
            float pitch = orbitPitch * Mathf.Deg2Rad;
            float yaw = orbitYaw * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch), -Mathf.Cos(yaw) * Mathf.Cos(pitch));
            focusCamera.transform.position = selected.FocusTarget + offset * orbitDistance;
            focusCamera.transform.rotation = Quaternion.LookRotation(selected.FocusTarget - focusCamera.transform.position, Vector3.up);
        }

        private void OnGUI()
        {
            const int x = 18;
            GUI.Box(new Rect(x - 6, 16, 273, selected == null ? 156 : 187), "OHT 3D DEMO v0.2.3");
            GUI.Label(new Rect(x, 45, 245, 24), "DATA: MOCK / NOT LIVE SIMULATOR");
            if (GUI.Button(new Rect(x, 72, 246, 35), changing ? "SWITCHING..." : holoMode ? "CLEANROOM MODE" : "HOLOGRAM MODE")) ToggleMode();
            if (GUI.Button(new Rect(x, 114, 246, 30), "RETURN TO OVERVIEW")) ReturnOverview();
            if (selected != null)
            {
                GUI.Label(new Rect(x, 149, 249, 25), "SELECTED: " + selected.EquipmentId + (selected.IsDemoFault ? "  [DEMO FAULT]" : ""));
                GUI.Label(new Rect(x, 173, 252, 24), "Right-drag: orbit | Wheel: zoom | Esc: back");
            }
        }

        private static Vector2 MousePosition()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
            return Input.mousePosition;
#endif
        }
        private static bool LeftClick()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }
        private static bool RightDrag()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.rightButton.isPressed;
#else
            return Input.GetMouseButton(1);
#endif
        }
        private static Vector2 MouseDelta()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.delta.ReadValue() : Vector2.zero;
#else
            return new Vector2(Input.GetAxis("Mouse X") * 8f, Input.GetAxis("Mouse Y") * 8f);
#endif
        }
        private static float ScrollY()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
#else
            return Input.mouseScrollDelta.y * 120f;
#endif
        }
        private static bool EscapePressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }
    }

    public sealed class DemoEquipment : MonoBehaviour
    {
        public string EquipmentId;
        public Vector3 FocusTarget;
        public Renderer Visual;
        public bool IsDemoFault;
        private Color originalColor;
        private bool initialized;

        public void SetDimmed(bool dimmed)
        {
            if (Visual == null) return;
            var p = new MaterialPropertyBlock();
            Visual.GetPropertyBlock(p);
            if (!initialized)
            {
                originalColor = new Color(.89f, .94f, .97f);
                initialized = true;
            }
            p.SetColor("_BaseColor", dimmed ? originalColor * .25f : originalColor);
            Visual.SetPropertyBlock(p);
        }
    }
}
