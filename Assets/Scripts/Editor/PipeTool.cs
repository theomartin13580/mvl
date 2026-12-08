using Quantum;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// "Tuyaux" tool: places pairs of linked enterable pipes (like the Pipes map) in the open map.
///  - Click "Placer une paire", then click twice in the Scene view: on the top of the first pipe, then on the top of
///    the second one (or on the bottom of a ceiling pipe). Positions snap to the tile grid (pipe = 2 tiles wide:
///    click between its two tiles).
///  - Options: floor / ceiling pipe for each end, two-way or one-way (A -> B), Mini Mario only.
///  - "Lier les 2 sélectionnés" links two existing pipes; "Vérifier" lists pipes with no exit.
/// Linked pipes are shown in the Scene view by a line (green = two-way, orange = one-way).
/// The pipe itself (the green tiles) is drawn with the tile palette as usual; this tool only adds the entrances.
/// Tools > MvLO > Tuyaux (entrée / sortie).
/// </summary>
public class PipeTool : EditorWindow {

    private const string PipePrefabPath = "Assets/QuantumUser/Resources/EntityPrototypes/World/EnterablePipe.prefab";
    private const string ParentName = "Pipes";
    private static readonly string[] EndTypes = { "Sol (entrer en appuyant bas)", "Plafond (entrer en appuyant haut)" };

    private int typeA, typeB;
    private bool oneWay, miniOnly;

    // Placement: 0 = off, 1 = waiting for A, 2 = waiting for B
    private static int placingStep;
    private static GameObject placedA;
    private static PipeTool instance;

    [MenuItem("Tools/MvLO/Tuyaux (entree - sortie)")]
    public static void Open() {
        GetWindow<PipeTool>("Tuyaux");
    }

    [InitializeOnLoadMethod]
    private static void Init() {
        SceneView.duringSceneGui -= DrawLinks;
        SceneView.duringSceneGui += DrawLinks;
    }

    public void OnEnable() {
        instance = this;
        SceneView.duringSceneGui += OnSceneGUI;
    }

    public void OnDisable() {
        SceneView.duringSceneGui -= OnSceneGUI;
        CancelPlacing();
        if (instance == this) {
            instance = null;
        }
    }

    public void OnGUI() {
        minSize = new Vector2(330, 290);
        EditorGUILayout.LabelField("Map ouverte : " + SceneManager.GetActiveScene().name, EditorStyles.boldLabel);
        EditorGUILayout.Space();

        typeA = EditorGUILayout.Popup("Tuyau A", typeA, EndTypes);
        typeB = EditorGUILayout.Popup("Tuyau B", typeB, EndTypes);
        oneWay = EditorGUILayout.Toggle(new GUIContent("Sens unique (A -> B)", "B est seulement une sortie : on ne peut pas y entrer."), oneWay);
        miniOnly = EditorGUILayout.Toggle(new GUIContent("Mini Mario seulement", "Seul Mario en mini champignon peut entrer."), miniOnly);
        EditorGUILayout.Space();

        if (placingStep == 0) {
            if (GUILayout.Button("Placer une paire (2 clics dans la scène)", GUILayout.Height(30))) {
                placingStep = 1;
                placedA = null;
                SceneView.lastActiveSceneView?.Focus();
            }
        } else {
            EditorGUILayout.HelpBox(placingStep == 1
                ? "Clique dans la scène sur le haut du tuyau A (entre ses 2 tuiles). Échap pour annuler."
                : "Clique maintenant sur le haut du tuyau B. Échap pour annuler.", MessageType.Info);
            if (GUILayout.Button("Annuler")) {
                CancelPlacing();
            }
        }

        EditorGUILayout.Space();
        if (GUILayout.Button("Lier les 2 tuyaux sélectionnés")) {
            LinkSelected();
        }
        if (GUILayout.Button("Vérifier les tuyaux de la map")) {
            CheckPipes();
        }

        EditorGUILayout.Space();
        EditorGUILayout.HelpBox("Dessine d'abord les tuyaux avec la palette de tuiles (tuiles de tuyau vertes), puis place les entrées ici. "
            + "Pense à sauvegarder la map (Ctrl+S) pour la baker.", MessageType.None);
    }

    //---Placement in the Scene view
    private void OnSceneGUI(SceneView view) {
        if (placingStep == 0) {
            return;
        }
        Event e = Event.current;
        HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));

        Vector2 snapped = Snap(HandleUtility.GUIPointToWorldRay(e.mousePosition).origin);
        bool ceiling = (placingStep == 1 ? typeA : typeB) == 1;
        Handles.color = placingStep == 1 ? Color.cyan : Color.yellow;
        Handles.DrawSolidDisc(snapped, Vector3.forward, 0.12f);
        Handles.DrawLine(snapped + Vector2.left * 0.5f, snapped + Vector2.right * 0.5f);
        Handles.Label(snapped + (ceiling ? Vector2.down : Vector2.up) * 0.4f, placingStep == 1 ? "A" : "B", EditorStyles.boldLabel);
        if (placedA) {
            Handles.DrawDottedLine(placedA.transform.position, snapped, 4);
        }
        view.Repaint();

        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) {
            CancelPlacing();
            e.Use();
            Repaint();
            return;
        }
        if (e.type != EventType.MouseDown || e.button != 0 || e.alt) {
            return;
        }
        e.Use();

        if (placingStep == 1) {
            placedA = CreatePipe(snapped, typeA == 1, enterable: true, "A");
            placingStep = placedA ? 2 : 0;
        } else {
            GameObject b = CreatePipe(snapped, typeB == 1, enterable: !oneWay, "B");
            if (b && placedA) {
                Link(placedA, b);
                Selection.objects = new Object[] { placedA, b };
                Debug.Log($"[Tuyaux] Paire créée : {placedA.name} <-> {b.name}{(oneWay ? " (sens unique)" : "")}. Sauvegarde la map (Ctrl+S).");
            }
            placingStep = 0;
            placedA = null;
        }
        Repaint();
    }

    private static void CancelPlacing() {
        if (placingStep == 2 && placedA) {
            Undo.DestroyObjectImmediate(placedA); // half-placed pair: remove A
        }
        placingStep = 0;
        placedA = null;
    }

    private static Vector2 Snap(Vector3 world) {
        // Tile = 0.5 unit; a pipe is 2 tiles wide, its entrance is between them = on a tile corner.
        return new Vector2(Mathf.Round(world.x * 2f) / 2f, Mathf.Round(world.y * 2f) / 2f);
    }

    private GameObject CreatePipe(Vector2 position, bool ceiling, bool enterable, string suffix) {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PipePrefabPath);
        if (!prefab) {
            Debug.LogError($"[Tuyaux] Prefab introuvable : {PipePrefabPath}");
            return null;
        }
        Scene scene = SceneManager.GetActiveScene();
        GameObject parent = scene.GetRootGameObjects().FirstOrDefault(g => g.name == ParentName);
        if (!parent) {
            parent = new GameObject(ParentName);
            SceneManager.MoveGameObjectToScene(parent, scene);
            Undo.RegisterCreatedObjectUndo(parent, "Create Pipes parent");
        }

        GameObject pipe = (GameObject) PrefabUtility.InstantiatePrefab(prefab, scene);
        Undo.RegisterCreatedObjectUndo(pipe, "Place pipe");
        pipe.transform.SetParent(parent.transform, false);
        pipe.transform.position = new Vector3(position.x, position.y, 0);
        pipe.transform.rotation = ceiling ? Quaternion.Euler(0, 0, 180) : Quaternion.identity;
        int index = parent.transform.childCount / 2 + 1;
        pipe.name = $"Tuyau {index}{suffix}{(ceiling ? " (plafond)" : "")}";

        var component = pipe.GetComponent<QPrototypeEnterablePipe>();
        component.Prototype.IsCeilingPipe = ceiling;
        component.Prototype.IsEnterable = enterable;
        component.Prototype.IsMiniOnly = miniOnly;
        EditorUtility.SetDirty(component);
        return pipe;
    }

    private static void Link(GameObject a, GameObject b) {
        var pa = a.GetComponent<QPrototypeEnterablePipe>();
        var pb = b.GetComponent<QPrototypeEnterablePipe>();
        Undo.RecordObjects(new Object[] { pa, pb }, "Link pipes");
        pa.Prototype.OtherPipe = b.GetComponent<QuantumEntityPrototype>();
        pb.Prototype.OtherPipe = a.GetComponent<QuantumEntityPrototype>();
        EditorUtility.SetDirty(pa);
        EditorUtility.SetDirty(pb);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(a.scene);
    }

    private static void LinkSelected() {
        GameObject[] pipes = Selection.gameObjects.Where(g => g.GetComponent<QPrototypeEnterablePipe>()).ToArray();
        if (pipes.Length != 2) {
            EditorUtility.DisplayDialog("Tuyaux", "Sélectionne exactement 2 tuyaux (EnterablePipe) dans la hiérarchie ou la scène.", "OK");
            return;
        }
        Link(pipes[0], pipes[1]);
        Debug.Log($"[Tuyaux] {pipes[0].name} <-> {pipes[1].name} liés. Sauvegarde la map (Ctrl+S).");
    }

    private static void CheckPipes() {
        var pipes = Object.FindObjectsByType<QPrototypeEnterablePipe>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
            .Where(p => p.gameObject.scene == SceneManager.GetActiveScene()).ToArray();
        int broken = 0;
        foreach (var pipe in pipes) {
            if (!pipe.Prototype.OtherPipe) {
                broken++;
                Debug.LogWarning($"[Tuyaux] {pipe.name} n'a pas de sortie (OtherPipe vide) : Mario resterait bloqué dedans.", pipe);
            }
        }
        string message = pipes.Length == 0 ? "Aucun tuyau dans cette map."
            : broken == 0 ? $"{pipes.Length} tuyaux, tous liés."
            : $"{broken} tuyau(x) sur {pipes.Length} sans sortie (voir la console, clique sur le message pour le sélectionner).";
        EditorUtility.DisplayDialog("Tuyaux", message, "OK");
    }

    //---Links drawn in the Scene view (always, for every map)
    private static void DrawLinks(SceneView view) {
        if (Application.isPlaying) {
            return;
        }
        var pipes = Object.FindObjectsByType<QPrototypeEnterablePipe>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (var pipe in pipes) {
            Vector3 from = pipe.transform.position;
            bool enterable = pipe.Prototype.IsEnterable;
            Handles.color = enterable ? new Color(0.2f, 1f, 0.3f) : new Color(1f, 0.5f, 0.1f);
            Handles.DrawWireDisc(from, Vector3.forward, 0.15f);

            if (!pipe.Prototype.OtherPipe) {
                Handles.color = Color.red;
                Handles.Label(from + Vector3.up * 0.3f, "sans sortie !");
                continue;
            }
            var other = pipe.Prototype.OtherPipe.GetComponent<QPrototypeEnterablePipe>();
            if (!enterable) {
                continue; // exit only: drawn by the pipe that leads here
            }
            bool twoWay = other && other.Prototype.IsEnterable;
            if (twoWay && pipe.GetInstanceID() > other.GetInstanceID()) {
                continue; // two-way: draw each pair once
            }
            Vector3 to = pipe.Prototype.OtherPipe.transform.position;
            Handles.color = twoWay ? new Color(0.2f, 1f, 0.3f, 0.8f) : new Color(1f, 0.5f, 0.1f, 0.9f);
            Handles.DrawDottedLine(from, to, 5);
            if (!twoWay) {
                // arrow toward the exit
                Vector3 dir = (to - from).normalized;
                Vector3 tip = to - dir * 0.2f;
                Vector3 side = Vector3.Cross(dir, Vector3.forward) * 0.15f;
                Handles.DrawLine(tip, tip - dir * 0.3f + side);
                Handles.DrawLine(tip, tip - dir * 0.3f - side);
            }
        }
    }
}
