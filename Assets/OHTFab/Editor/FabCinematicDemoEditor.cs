using UnityEngine;
using UnityEditor;
using UnityEditorInternal;
using UnityEditor.SceneManagement;

namespace OHTFab.Editor
{
    [CustomEditor(typeof(FabCinematicDemoController))]
    public sealed class FabCinematicDemoEditor : UnityEditor.Editor
    {
        private ReorderableList list;
        private string listProperty;
        private void BindShotList(string propertyName)
        {
            if(list!=null && propertyName==listProperty)return;
            listProperty=propertyName;
            var property=serializedObject.FindProperty(propertyName);
            list=new ReorderableList(serializedObject,property,true,true,true,true);
            list.drawHeaderCallback=rect=>EditorGUI.LabelField(rect,"Shots · drag to reorder / expand to edit");
            list.elementHeightCallback=index=>EditorGUI.GetPropertyHeight(property.GetArrayElementAtIndex(index),true)+6;
            list.drawElementCallback=(rect,index,active,focused)=>
            {
                var shot=property.GetArrayElementAtIndex(index);
                string label=(index+1)+". "+shot.FindPropertyRelative("name").stringValue+
                    "  ["+shot.FindPropertyRelative("duration").floatValue.ToString("0.##")+"s]";
                rect.y+=2;rect.height=EditorGUI.GetPropertyHeight(shot,true);
                EditorGUI.PropertyField(rect,shot,new GUIContent(label),true);
            };
            list.onAddCallback=_=>
            {
                serializedObject.ApplyModifiedProperties();
                var controller=(FabCinematicDemoController)target;
                Undo.RecordObject(controller,"Add cinematic shot");
                controller.ConfiguredShots.Add(new FabDemoShot());EditorUtility.SetDirty(controller);
                serializedObject.Update();list.index=controller.ConfiguredShots.Count-1;
            };
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var controller=(FabCinematicDemoController)target;
            EditorGUILayout.HelpBox("F10 · start     ESC · restore control",MessageType.Info);
            using(new EditorGUI.DisabledScope(controller.IsRunning))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("program"));
            bool narrated=serializedObject.FindProperty("program").enumValueIndex==(int)FabDemoProgram.NarratedFlyover;
            if(narrated)
                DrawPropertiesExcluding(serializedObject,"m_Script","program","shots","presentationShots");
            else
                DrawPropertiesExcluding(serializedObject,"m_Script","program","shots","presentationShots",
                    "cuePresentationReplay","presentationReplayStartSeconds","aerialCruiseSpeed","aerialPanSpeed");
            serializedObject.ApplyModifiedProperties();
            BindShotList(narrated?"presentationShots":"shots");
            EditorGUILayout.Space();list.DoLayoutList();
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.LabelField("Total take",controller.TotalDuration.ToString("0.##")+" seconds");
            if(controller.IsRunning)
                EditorGUILayout.LabelField("Now",(controller.CurrentShotIndex+1)+" / "+(controller.CurrentTargetId??"FAB")+
                    (controller.UsingFallback?" · fallback":""));
            using(new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                EditorGUILayout.BeginHorizontal();
                if(GUILayout.Button("Start Demo"))controller.StartDemo();
                if(GUILayout.Button("Stop / Restore"))controller.StopDemo();
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Capture selected shot's camera pose",EditorStyles.boldLabel);
            using(new EditorGUI.DisabledScope(!Application.isPlaying || controller.IsRunning || list.index<0 || list.index>=controller.ConfiguredShots.Count))
            {
                EditorGUILayout.BeginHorizontal();
                if(GUILayout.Button("Game → Start"))Capture(Camera.main,false);
                if(GUILayout.Button("Game → End"))Capture(Camera.main,true);
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.BeginHorizontal();
                if(GUILayout.Button("Scene → Start"))Capture(SceneView.lastActiveSceneView?.camera,false);
                if(GUILayout.Button("Scene → End"))Capture(SceneView.lastActiveSceneView?.camera,true);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.HelpBox("Capture in Play Mode while the demo is stopped. Select the subject using normal FAB controls first. Copy this component, exit Play, then Paste Component Values to retain edits.",MessageType.None);
            using(new EditorGUI.DisabledScope(controller.IsRunning))
            if(GUILayout.Button(narrated?"Reset narrated 105-second preset":"Reset quick 35-second preset"))
            {
                Undo.RecordObject(controller,"Reset cinematic preset");
                if(narrated)controller.presentationShots=FabCinematicDemoController.CreatePresentationShots();
                else controller.shots=FabCinematicDemoController.CreateDefaultShots();
                EditorUtility.SetDirty(controller);
                serializedObject.Update();
            }
            if(controller.IsRunning)Repaint();
        }

        private void Capture(Camera camera,bool end)
        {
            var controller=(FabCinematicDemoController)target;
            if(camera==null || !controller.TryGetAuthoringReference(out var bounds,out var subject))return;
            var shot=controller.ConfiguredShots[list.index];
            Vector3 position=camera.transform.position;
            if(end && shot.kind!=FabDemoShotKind.DashboardHandoff)position-=shot.trackingTravel;
            if(shot.positionSpace==FabDemoSpace.TargetOffset)position-=subject+shot.lookAtOffset;
            else if(shot.positionSpace==FabDemoSpace.FabRelative)
            {
                position-=bounds.center;
                Vector3 size=bounds.size;
                position=new Vector3(position.x/Mathf.Max(1,size.x),position.y/Mathf.Max(size.x,size.z,1),position.z/Mathf.Max(1,size.z));
            }
            Undo.RecordObject(controller,"Capture cinematic pose");
            if(end){shot.endPosition=position;shot.endEuler=camera.transform.eulerAngles;shot.endFov=camera.fieldOfView;}
            else{shot.startPosition=position;shot.startEuler=camera.transform.eulerAngles;shot.startFov=camera.fieldOfView;}
            EditorUtility.SetDirty(controller);serializedObject.Update();
        }

        [MenuItem("Tools/OHT FAB/Cinematic Demo/Install in Open Scene")]
        public static void Install()
        {
            var fab=Object.FindFirstObjectByType<FabBootstrap>();
            if(fab==null)throw new System.InvalidOperationException("Open the FAB SampleScene first.");
            var controller=fab.GetComponent<FabCinematicDemoController>();
            if(controller==null)controller=Undo.AddComponent<FabCinematicDemoController>(fab.gameObject);
            Selection.activeGameObject=fab.gameObject;
            EditorSceneManager.MarkSceneDirty(fab.gameObject.scene);
        }

        public static void InstallForBatch()
        {
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
            Install();
            EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log("[FAB DEMO] Installed persistent Inspector controller in SampleScene.");
        }
    }
}
