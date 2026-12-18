using UnityEngine;
using System.Collections.Generic;

[DisallowMultipleComponent]
public class RobotStatusDisplay : MonoBehaviour
{
    [Header("Visibility")]
    public bool showStatus = true;
    public bool showPath = true;
    public bool showDestination = true;

    [Header("Overhead label")]
    public Camera viewCamera;
    public Font labelFont;
    public float labelHeight = 2f;
    [Min(0.001f)] public float characterSize = 0.04f;
    public Color labelColor = Color.white;

    [Header("Navigation lines")]
    public Color routeColor = new Color(0.2f, 0.85f, 1f);
    public Color waitingColor = new Color(1f, 0.65f, 0.1f);
    public float groundHeight = 0.08f; // World-space Y: set to warehouse floor Y + 0.08
    [Min(0.01f)] public float lineWidth = 0.08f;
    [Min(0.05f)] public float destinationRadius = 0.35f;
    public Material lineMaterial; // Optional; assign an unlit material if the automatic shader is missing.

    private TextMesh label;
    private LineRenderer routeLine, destinationRing;
    private Material routeMaterial, ringMaterial;
    private List<Vector3> route;
    private int nextWaypoint;
    private bool waiting;
    private bool hasDestination;
    private Vector3 destination;
    private string destinationName = "";
    private string activity = "Idle";
    private float battery = -1f;
    private string lastText;

    void Awake()
    {
        GameObject labelObject = new GameObject("Robot status label");
        labelObject.transform.SetParent(transform, false);
        label = labelObject.AddComponent<TextMesh>();
        label.anchor = TextAnchor.LowerCenter;
        label.alignment = TextAlignment.Center;
        label.fontSize = 48;
        label.characterSize = characterSize;
        label.color = labelColor;
        label.richText = true;
        Font font = labelFont;
        if (font == null)
        {
#if UNITY_2022_2_OR_NEWER
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
#else
            font = Resources.GetBuiltinResource<Font>("Arial.ttf");
#endif
        }
        if (font != null)
        {
            label.font = font;
            label.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        }

        routeLine = CreateLine("Remaining A-star path", out routeMaterial);
        destinationRing = CreateLine("Destination marker", out ringMaterial);
        destinationRing.loop = true;
        routeLine.enabled = false;
        destinationRing.enabled = false;
    }

    LineRenderer CreateLine(string objectName, out Material material)
    {
        GameObject child = new GameObject(objectName);
        child.transform.SetParent(transform, false);
        LineRenderer lr = child.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.alignment = LineAlignment.View;
        lr.numCornerVertices = 4;
        lr.numCapVertices = 4;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        material = null;
        if (lineMaterial != null)
            material = new Material(lineMaterial);
        else
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader != null) material = new Material(shader);
        }
        if (material != null) lr.sharedMaterial = material;
        else Debug.LogWarning("Assign an unlit Line Material to RobotStatusDisplay.", this);
        return lr;
    }

    public void SetStatus(string state, float percentage)
    {
        activity = state;
        battery = Mathf.Clamp(percentage, 0f, 100f);
    }

    public void SetDestinationName(string name)
    {
        destinationName = name ?? "";
    }

    public void SetRoute(List<Vector3> path, int waypointIndex, Vector3 endpoint)
    {
        route = path;
        nextWaypoint = waypointIndex;
        destination = endpoint;
        hasDestination = true;
    }

    public void SetWaypoint(int index) { nextWaypoint = index; }
    public void SetWaiting(bool value) { waiting = value; }

    public void FinishRoute()
    {
        route = null;
        waiting = false;
    }

    public void ClearRoute()
    {
        route = null;
        hasDestination = false;
        waiting = false;
        destinationName = "";
    }

    Vector3 OnFloor(Vector3 point)
    {
        return new Vector3(point.x, groundHeight, point.z);
    }

    void SetLineColor(LineRenderer line, Material material, Color color)
    {
        line.startColor = color;
        line.endColor = color;
        if (material != null && material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", color);
        else if (material != null && material.HasProperty("_Color"))
            material.SetColor("_Color", material.shader.name == "Sprites/Default" ? Color.white : color);
    }

    void LateUpdate()
    {
        if (label == null) return;
        Camera cam = viewCamera != null ? viewCamera : Camera.main;
        label.gameObject.SetActive(showStatus);
        if (showStatus)
        {
            label.transform.position = transform.position + Vector3.up * labelHeight;
            if (cam != null) label.transform.rotation = cam.transform.rotation;
            label.characterSize = characterSize;
            label.color = labelColor;
            string batteryColor = battery <= 25f ? "#FF6666" :
                                  battery <= 50f ? "#FFD166" : "#80F0A0";
            string batteryText = battery < 0f ? "Battery: N/A" :
                "<color=" + batteryColor + ">Battery: " + battery.ToString("0") + "%</color>";
            string status = waiting ? "Waiting / recalculating" : activity;
            string nextText = status + (string.IsNullOrEmpty(destinationName) ? "" :
                "\n" + destinationName) + "\n" + batteryText;
            if (nextText != lastText) { label.text = nextText; lastText = nextText; }
        }

        int remaining = route == null ? 0 : Mathf.Max(0, route.Count - nextWaypoint);
        routeLine.enabled = showPath && remaining > 0;
        destinationRing.enabled = showDestination && hasDestination;
        Color color = waiting ? waitingColor : routeColor;

        if (routeLine.enabled)
        {
            routeLine.startWidth = routeLine.endWidth = lineWidth;
            SetLineColor(routeLine, routeMaterial, color);
            routeLine.positionCount = remaining + 1;
            routeLine.SetPosition(0, OnFloor(transform.position));
            for (int i = 0; i < remaining; i++)
                routeLine.SetPosition(i + 1, OnFloor(route[nextWaypoint + i]));
        }
        if (destinationRing.enabled)
        {
            destinationRing.startWidth = destinationRing.endWidth = lineWidth;
            SetLineColor(destinationRing, ringMaterial, color);
            destinationRing.positionCount = 48;
            for (int i = 0; i < 48; i++)
            {
                float angle = i * Mathf.PI * 2f / 48f;
                destinationRing.SetPosition(i, OnFloor(destination) +
                    new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * destinationRadius);
            }
        }
    }

    void OnDisable()
    {
        if (label != null) label.gameObject.SetActive(false);
        if (routeLine != null) routeLine.enabled = false;
        if (destinationRing != null) destinationRing.enabled = false;
    }

    void OnDestroy()
    {
        if (routeMaterial != null) Destroy(routeMaterial);
        if (ringMaterial != null) Destroy(ringMaterial);
        if (label != null) Destroy(label.gameObject);
        if (routeLine != null) Destroy(routeLine.gameObject);
        if (destinationRing != null) Destroy(destinationRing.gameObject);
    }
}
