using UnityEngine;
using System.Collections;
using System.Collections.Generic;

public class RobotLightRepair : MonoBehaviour
{
    public enum RobotState { Patrolling, Searching, MovingToLight, Repairing }

    [Header("Pathfinding")]
    public AStarPathfinder pathfinder;
    public Transform[] patrolPoints;
    [Min(0.01f)] public float movementSpeed = 2f;
    [Min(1f)] public float rotationSpeed = 180f;

    [Header("Vision")]
    public Transform eyePoint;
    [Min(0.1f)] public float visionRange = 8f;
    [Range(1f, 360f)] public float fieldOfView = 90f;
    public LayerMask obstacleMask = ~0;
    [Min(0.02f)] public float scanInterval = 0.1f;

    [Header("Repair")]
    [Min(0.1f)] public float repairDistance = 1.5f;
    [Min(0f)] public float repairTime = 2f;
    [Min(0.1f)] public float retryDelay = 5f;

    [Header("State (runtime)")]
    [SerializeField] private RobotState currentState;
    [SerializeField] private RandomLight targetLight;

    private RandomLight[] lights;
    private int patrolIndex;
    private float nextScanTime;
    private readonly Dictionary<RandomLight, float> retryTimes =
        new Dictionary<RandomLight, float>();

    private Vector3 EyePosition
    {
        get { return eyePoint != null ? eyePoint.position : transform.position + Vector3.up; }
    }

    void Start()
    {
        if (pathfinder == null)
        {
            Debug.LogError("Robot requires an AStarPathfinder!", this);
            return;
        }

        RefreshLights();
        StartCoroutine(RunMaintenance());
    }

    // call again if lights are spawned after the robot starts
    public void RefreshLights()
    {
#if UNITY_2023_1_OR_NEWER
        lights = FindObjectsByType<RandomLight>(FindObjectsSortMode.None);
#else
        lights = FindObjectsOfType<RandomLight>();
#endif
    }

    IEnumerator RunMaintenance()
    {
        while (true)
        {
            currentState = RobotState.Patrolling;
            ScanForBrokenLights(true);

            // Patrol movement can be interrupted as soon as a light is detected.
            if (targetLight == null && patrolPoints != null && patrolPoints.Length > 0)
            {
                Transform point = patrolPoints[patrolIndex];
                patrolIndex = (patrolIndex + 1) % patrolPoints.Length;

                if (point != null)
                {
                    List<Vector3> path = pathfinder.FindPath(
                        transform.position, GroundPosition(point.position));
                    yield return StartCoroutine(FollowPath(path, true));
                }
            }

            // At a patrol stop, turn around and actively look for broken lights.
            if (targetLight == null)
            {
                currentState = RobotState.Searching;
                yield return StartCoroutine(LookAround());
            }

            if (targetLight != null)
            {
                RandomLight light = targetLight;
                yield return StartCoroutine(RepairTarget(light));
                targetLight = null;
            }

            yield return null;
        }
    }

    void ScanForBrokenLights(bool force = false)
    {
        if (!force && Time.time < nextScanTime) return;
        nextScanTime = Time.time + Mathf.Max(0.02f, scanInterval);

        RandomLight closest = null;
        float closestDistance = float.PositiveInfinity;

        foreach (RandomLight light in lights)
        {
            if (light == null || !light.isActiveAndEnabled || !light.isBroken)
                continue;

            float retryTime;
            if (retryTimes.TryGetValue(light, out retryTime))
            {
                if (Time.time < retryTime) continue;
                retryTimes.Remove(light);
            }

            Vector3 direction = light.transform.position - EyePosition;
            direction.y = 0f;
            float distance = direction.magnitude;

            if (distance > visionRange || distance >= closestDistance) continue;

            // allows detection of overhead lights
            Vector3 forward = transform.forward;
            forward.y = 0f;
            if (direction.sqrMagnitude > 0.0001f &&
                Vector3.Angle(forward, direction) > fieldOfView * 0.5f)
                continue;

            if (!HasLineOfSight(light, EyePosition)) continue;

            closest = light;
            closestDistance = distance;
        }

        targetLight = closest;

        if (targetLight != null)
        {
            Debug.Log("Detected broken light: " + targetLight.name);
        }
    }


    bool HasLineOfSight(RandomLight light, Vector3 origin)
    {
        Vector3 direction = light.transform.position - origin;
        float distance = direction.magnitude;

        if (distance < 0.001f)
            return true;

        RaycastHit[] hits = Physics.RaycastAll(
            origin,
            direction.normalized,
            distance,
            obstacleMask,
            QueryTriggerInteraction.Ignore
        );

        foreach (RaycastHit hit in hits)
        {
            // Ignore the robot's own colliders.
            if (hit.transform == transform ||
                hit.transform.IsChildOf(transform))
                continue;

            // Ignore the target light's colliders.
            if (hit.collider.GetComponentInParent<RandomLight>() == light)
                continue;

            Debug.DrawLine(origin, hit.point, Color.red, 0.2f);

            Debug.Log("Vision blocked by: " + hit.collider.name +
                      " when looking at: " + light.name);

            return false;
        }

        Debug.DrawLine(origin, light.transform.position, Color.green, 0.2f);

        return true;
    }


    IEnumerator LookAround()
    {
        float remaining = 360f;
        ScanForBrokenLights(true);

        while (remaining > 0f && targetLight == null)
        {
            float step = Mathf.Min(remaining,
                Mathf.Max(1f, rotationSpeed) * Time.deltaTime);
            transform.Rotate(Vector3.up, step, Space.World);
            remaining -= step;
            ScanForBrokenLights();
            yield return null;
        }

        if (targetLight == null) ScanForBrokenLights(true);
    }

    IEnumerator RepairTarget(RandomLight light)
    {
        if (light == null || !light.isActiveAndEnabled || !light.isBroken) yield break;

        currentState = RobotState.MovingToLight;

        if (!CanRepair(light))
        {
            List<Vector3> path = FindRepairPath(light);
            if (path != null)
                yield return StartCoroutine(FollowPath(path, false));
        }

        if (light == null || !light.isActiveAndEnabled || !light.isBroken) yield break;

        // doesnt repair a light if the path failed
        if (!CanRepair(light))
        {
            retryTimes[light] = Time.time + Mathf.Max(0.1f, retryDelay);
            Debug.LogWarning("Robot cannot reach light: " + light.name, this);
            yield break;
        }

        currentState = RobotState.Repairing;
        Vector3 direction = light.transform.position - transform.position;
        direction.y = 0f;

        if (direction.sqrMagnitude > 0.0001f)
        {
            Quaternion facing = Quaternion.LookRotation(direction);
            while (Quaternion.Angle(transform.rotation, facing) > 0.5f)
            {
                transform.rotation = Quaternion.RotateTowards(transform.rotation,
                    facing, Mathf.Max(1f, rotationSpeed) * Time.deltaTime);
                yield return null;
            }
            transform.rotation = facing;
        }

        Debug.Log("Repairing light: " + light.name, this);
        yield return new WaitForSeconds(Mathf.Max(0f, repairTime));

        if (light != null && light.isActiveAndEnabled && light.isBroken)
        {
            if (CanRepair(light))
            {
                light.RepairLight();
                retryTimes.Remove(light);
                Debug.Log("Light repaired: " + light.name, this);
            }
            else
            {
                retryTimes[light] = Time.time + Mathf.Max(0.1f, retryDelay);
            }
        }
    }

    bool CanRepair(RandomLight light)
    {
        return Vector3.Distance(transform.position, GroundPosition(light.transform.position))
            <= repairDistance && HasLineOfSight(light, EyePosition);
    }

    List<Vector3> FindRepairPath(RandomLight light)
    {
        Vector3 centre = GroundPosition(light.transform.position);
        List<Vector3> bestPath = null;
        float bestLength = float.PositiveInfinity;

        for (int i = -1; i < 8; i++)
        {
            Vector3 destination = centre;
            if (i >= 0)
                destination += Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward
                    * (repairDistance * 0.75f);

            List<Vector3> path = pathfinder.FindPath(transform.position, destination);
            if (path == null || path.Count == 0) continue;

            Vector3 end = GroundPosition(path[path.Count - 1]);
            if (Vector3.Distance(end, centre) > repairDistance) continue;

            Vector3 predictedEye = EyePosition + (end - transform.position);
            if (!HasLineOfSight(light, predictedEye)) continue;

            float length = 0f;
            Vector3 previous = transform.position;
            foreach (Vector3 waypoint in path)
            {
                Vector3 next = GroundPosition(waypoint);
                length += Vector3.Distance(previous, next);
                previous = next;
            }

            if (length < bestLength)
            {
                bestLength = length;
                // in case pathfinder reuses its internal list.
                bestPath = new List<Vector3>(path);
            }
        }

        return bestPath;
    }

    Vector3 GroundPosition(Vector3 position)
    {
        return new Vector3(position.x, transform.position.y, position.z);
    }

    IEnumerator FollowPath(List<Vector3> path, bool searchWhileMoving)
    {
        if (path == null || path.Count == 0) yield break;

        foreach (Vector3 waypoint in path)
        {
            Vector3 target = GroundPosition(waypoint);

            while (Vector3.Distance(transform.position, target) > 0.05f)
            {
                if (searchWhileMoving)
                {
                    ScanForBrokenLights();
                    if (targetLight != null) yield break;
                }

                Vector3 direction = (target - transform.position).normalized;
                if (direction.sqrMagnitude > 0.001f)
                {
                    Quaternion targetRotation = Quaternion.LookRotation(direction);
                    transform.rotation = Quaternion.RotateTowards(transform.rotation,
                        targetRotation, Mathf.Max(1f, rotationSpeed) * Time.deltaTime);
                }

                transform.position = Vector3.MoveTowards(transform.position,
                    target, Mathf.Max(0.01f, movementSpeed) * Time.deltaTime);

                yield return null;
            }
        }
    }

    // field of view and repair range in scene
    void OnDrawGizmosSelected()
    {
        Vector3 origin = EyePosition;
        Vector3 forward = transform.forward;
        forward.y = 0f;
        forward.Normalize();
        float halfAngle = fieldOfView * 0.5f;

        Gizmos.color = Color.yellow;
        Vector3 previous = origin + Quaternion.Euler(0f, -halfAngle, 0f)
            * forward * visionRange;
        Gizmos.DrawLine(origin, previous);

        for (int i = 1; i <= 40; i++)
        {
            float angle = Mathf.Lerp(-halfAngle, halfAngle, i / 40f);
            Vector3 next = origin + Quaternion.Euler(0f, angle, 0f)
                * forward * visionRange;
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
        Gizmos.DrawLine(origin, previous);

        Gizmos.color = Color.green;
        previous = transform.position + Vector3.forward * repairDistance;
        for (int i = 1; i <= 40; i++)
        {
            Vector3 next = transform.position + Quaternion.Euler(0f, i * 9f, 0f)
                * Vector3.forward * repairDistance;
            Gizmos.DrawLine(previous, next);
            previous = next;
        }

        if (targetLight != null)
        {
            Gizmos.color = Color.red;
            Gizmos.DrawLine(origin, targetLight.transform.position);
        }
    }
}
