using UnityEditor;
using UnityEngine;

/// <summary>
/// Custom Scene View and Inspector editor for <see cref="CloudFlightPath"/>.
/// Allows dragging waypoints directly in Edit Mode, adding/removing points,
/// snapping the entry point to <see cref="CloudFlightPath.entryHeight"/>, and
/// auto-generating a smooth default curve to Cloud Blossom Island.
/// </summary>
[CustomEditor(typeof(CloudFlightPath))]
public class CloudFlightPathEditor : Editor
{
    private int _selectedIndex = -1;

    [MenuItem("Jannah/Animals/Create or Select Pegasus Cloud Flight Path")]
    public static void CreateOrSelectPath()
    {
        CloudFlightPath existing = Object.FindFirstObjectByType<CloudFlightPath>();
        if (existing != null)
        {
            Selection.activeGameObject = existing.gameObject;
            EditorGUIUtility.PingObject(existing.gameObject);
            return;
        }

        GameObject go = new GameObject("Pegasus Cloud Flight Path");
        GameObject cloudIslands = GameObject.Find("Cloud Islands");
        if (cloudIslands != null)
        {
            go.transform.SetParent(cloudIslands.transform, worldPositionStays: true);
        }

        CloudFlightPath path = go.AddComponent<CloudFlightPath>();
        path.PopulateDefaultPath();
        Undo.RegisterCreatedObjectUndo(go, "Create Pegasus Cloud Flight Path");
        Selection.activeGameObject = go;
        EditorGUIUtility.PingObject(go);
    }

    public override void OnInspectorGUI()
    {
        CloudFlightPath path = (CloudFlightPath)target;

        EditorGUILayout.HelpBox(
            "Edit Mode Controls:\n" +
            "• Click any waypoint in the Scene View to select and drag it.\n" +
            "• Waypoint 0 is the Garden Entry point (starts at Entry Height above Jannah Garden).\n" +
            "• The last waypoint is the Cloud Landing point.",
            MessageType.Info);

        DrawDefaultInspector();

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Path Tools", EditorStyles.boldLabel);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Add Waypoint"))
            {
                Undo.RecordObject(path, "Add Flight Waypoint");
                AddWaypoint(path);
                EditorUtility.SetDirty(path);
            }

            GUI.enabled = path.waypoints != null && path.waypoints.Count > 2 &&
                          _selectedIndex >= 0 && _selectedIndex < path.waypoints.Count;
            if (GUILayout.Button("Remove Selected"))
            {
                Undo.RecordObject(path, "Remove Flight Waypoint");
                path.waypoints.RemoveAt(_selectedIndex);
                _selectedIndex = Mathf.Clamp(_selectedIndex, 0, path.waypoints.Count - 1);
                EditorUtility.SetDirty(path);
            }
            GUI.enabled = true;
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Snap Entry to Entry Height"))
            {
                Undo.RecordObject(path, "Snap Entry Waypoint to Height");
                path.SnapEntryToHeight();
                EditorUtility.SetDirty(path);
            }

            if (GUILayout.Button("Auto-Generate Default Path"))
            {
                Undo.RecordObject(path, "Auto-Generate Cloud Flight Path");
                path.PopulateDefaultPath();
                _selectedIndex = 0;
                EditorUtility.SetDirty(path);
            }
        }
    }

    private void AddWaypoint(CloudFlightPath path)
    {
        if (path.waypoints == null || path.waypoints.Count == 0)
        {
            path.PopulateDefaultPath();
            _selectedIndex = 0;
            return;
        }

        if (_selectedIndex >= 0 && _selectedIndex < path.waypoints.Count - 1)
        {
            // Insert halfway between selected waypoint and the next one.
            Vector3 mid = Vector3.Lerp(path.waypoints[_selectedIndex], path.waypoints[_selectedIndex + 1], 0.5f);
            path.waypoints.Insert(_selectedIndex + 1, mid);
            _selectedIndex++;
        }
        else if (path.waypoints.Count >= 2)
        {
            // Insert before the final cloud landing point so the landing point stays last.
            int last = path.waypoints.Count - 1;
            Vector3 mid = Vector3.Lerp(path.waypoints[last - 1], path.waypoints[last], 0.5f);
            path.waypoints.Insert(last, mid);
            _selectedIndex = last;
        }
        else
        {
            path.waypoints.Add(path.waypoints[0] + Vector3.forward * 15f + Vector3.up * 10f);
            _selectedIndex = path.waypoints.Count - 1;
        }
    }

    private void OnSceneGUI()
    {
        CloudFlightPath path = (CloudFlightPath)target;
        if (path.waypoints == null || path.waypoints.Count == 0) return;

        for (int i = 0; i < path.waypoints.Count; i++)
        {
            Vector3 worldPos = path.GetWorldWaypoint(i);
            float handleSize = HandleUtility.GetHandleSize(worldPos) * 0.14f;

            // Label each waypoint clearly in the Scene View.
            string label = i == 0
                ? $"Entry (H: {path.entryHeight:0.#}m)"
                : (i == path.waypoints.Count - 1 ? "Cloud Landing" : $"WP {i}");
            Handles.Label(worldPos + Vector3.up * (handleSize * 1.4f), label);

            // Clickable button to select a waypoint.
            Handles.color = i == 0 ? path.entryColor : (i == path.waypoints.Count - 1 ? path.endColor : path.waypointColor);
            if (Handles.Button(worldPos, Quaternion.identity, handleSize, handleSize * 1.2f, Handles.SphereHandleCap))
            {
                _selectedIndex = i;
                Repaint();
            }

            // Show full 3D position handle for the selected waypoint.
            if (_selectedIndex == i)
            {
                EditorGUI.BeginChangeCheck();
                Vector3 newWorldPos = Handles.PositionHandle(worldPos, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(path, "Move Cloud Flight Waypoint");
                    path.SetWorldWaypoint(i, newWorldPos);
                    EditorUtility.SetDirty(path);
                }
            }
        }
    }
}
