using UnityEngine;
using System.Collections;
using System.Collections.Generic;

[RequireComponent(typeof(RobotCollisionAvoidance))]
public class RobotLightRepair : MonoBehaviour
{
    public enum RobotState { Patrolling, Searching, MovingToLight, Repairing, MovingToCharger, Charging, Blocked }
    public RobotCollisionAvoidance collisionAvoidance;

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

    [Header("Battery (percentage)")]
    public Transform chargingPoint;
    [SerializeField, Range(0f, 100f)] private float battery = 100f;
    [Range(0f, 100f)] public float lowBatteryThreshold = 25f;
    [Min(0f)] public float batteryDrainPerUnit = 1f;
    [Min(0.01f)] public float chargePerSecond = 20f;
    [Range(0f, 100f)] public float batteryReserve = 5f;

    [Header("State (runtime)")]
    [SerializeField] private RobotState currentState;
    [SerializeField] private RandomLight targetLight;

    public float Battery => battery;
    public RobotState CurrentState => currentState;
    private float DrainRate => Mathf.Max(0f, batteryDrainPerUnit);
    private const float Epsilon = 0.0001f;
    private bool LowBattery => battery < 100f - Epsilon && battery <= lowBatteryThreshold;
    private bool rechargeRequested;
    private RobotStatusDisplay display;
    private string destinationName = "";

    void LateUpdate()
    {
        if (display == null) return;
        string status;
        switch (currentState)
        {
            case RobotState.Patrolling: status = "Patrolling"; break;
            case RobotState.Searching: status = "Searching for broken lights"; break;
            case RobotState.MovingToLight: status = "Going to broken light"; break;
            case RobotState.Repairing: status = "Repairing light"; break;
            case RobotState.MovingToCharger: status = "Going to charger"; break;
            case RobotState.Charging: status = "Charging"; break;
            default: status = "Blocked"; break;
        }
        if (currentState == RobotState.Searching || currentState == RobotState.Blocked) display.ClearRoute();
        display.SetStatus(status, battery);
        display.SetDestinationName(destinationName);
    }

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
        collisionAvoidance = GetComponent<RobotCollisionAvoidance>();
        display = GetComponent<RobotStatusDisplay>();
        if (pathfinder == null || pathfinder.grid == null || chargingPoint == null)
        {
            currentState = RobotState.Blocked;
            Debug.LogError("Assign the pathfinder, grid and charging point.", this);
            return;
        }

        battery = Mathf.Clamp(battery, 0f, 100f);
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
            if (rechargeRequested || LowBattery)
            {
                targetLight = null;
                yield return StartCoroutine(ChargeBattery());
                if (rechargeRequested)
                    yield return new WaitForSeconds(Mathf.Max(0.1f, retryDelay));
                continue;
            }
            currentState = RobotState.Patrolling;
            destinationName = "";
            ScanForBrokenLights(true);

            if (targetLight == null && patrolPoints != null && patrolPoints.Length > 0)
            {
                Transform point = patrolPoints[patrolIndex];
                if (point != null)
                {
                    destinationName = point.name;
                    List<Vector3> path = FindRoute(transform.position, point.position);
                    float required;
                    if (TryRequiredBattery(path, out required))
                    {
                        if (battery + Epsilon >= required)
                        {
                            yield return StartCoroutine(FollowPath(path, true));
                            if (rechargeRequested || LowBattery) continue;
                        }
                        else if (battery < 100f - Epsilon)
                        {
                            rechargeRequested = true;
                            continue;
                        }
                        else Debug.LogWarning("Patrol exceeds battery capacity: " + point.name, this);
                    }
                    else Debug.LogWarning("Cannot patrol and return to charger: " + point.name, this);
                }
                patrolIndex = (patrolIndex + 1) % patrolPoints.Length;
            }

            if (targetLight == null)
            {
                destinationName = "";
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
        destinationName = light.name;

        List<Vector3> path = CanRepair(light) ? new List<Vector3>() : FindRepairPath(light);
        float required;
        if (!TryRequiredBattery(path, out required))
        {
            retryTimes[light] = Time.time + Mathf.Max(0.1f, retryDelay);
            yield break;
        }
        if (battery + Epsilon < required)
        {
            if (battery < 100f - Epsilon) rechargeRequested = true;
            else retryTimes[light] = Time.time + Mathf.Max(0.1f, retryDelay);
            yield break;
        }
        yield return StartCoroutine(FollowPath(path, false));
        if (!collisionAvoidance.ReachedDestination) yield break;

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

            List<Vector3> path = FindRoute(transform.position, destination);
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

            List<Vector3> returnPath = FindRoute(end, chargingPoint.position);
            if (returnPath == null) continue;
            length += PathLength(end, returnPath);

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

    bool InsideGrid(Vector3 point)
    {
        GridManager grid = pathfinder.grid;
        Vector3 offset = point - grid.transform.position;
        return Mathf.Abs(offset.x) <= grid.gridWorldSize.x * 0.5f &&
               Mathf.Abs(offset.z) <= grid.gridWorldSize.y * 0.5f;
    }

    List<Vector3> FindRoute(Vector3 start, Vector3 destination)
    {
        if (!InsideGrid(start) || !InsideGrid(destination)) return null;
        return pathfinder.FindPath(start, destination);
    }

    float PathLength(Vector3 start, List<Vector3> path)
    {
        float length = 0f;
        Vector3 previous = GroundPosition(start);
        foreach (Vector3 waypoint in path)
        {
            Vector3 next = GroundPosition(waypoint);
            length += Vector3.Distance(previous, next);
            previous = next;
        }
        return length;
    }

    bool TryRequiredBattery(List<Vector3> path, out float required)
    {
        required = 0f;
        if (path == null) return false;
        Vector3 start = transform.position;
        Vector3 end = path.Count == 0 ? start : GroundPosition(path[path.Count - 1]);
        List<Vector3> returnPath = FindRoute(end, chargingPoint.position);
        if (returnPath == null) return false;
        required = (PathLength(start, path) + PathLength(end, returnPath)) * DrainRate +
            Mathf.Clamp(batteryReserve, 0f, 100f);
        return true;
    }

    IEnumerator ChargeBattery()
    {
        rechargeRequested = true;
        destinationName = chargingPoint.name;
        List<Vector3> path = FindRoute(transform.position, chargingPoint.position);
        if (path == null || PathLength(transform.position, path) * DrainRate > battery + Epsilon)
        {
            currentState = RobotState.Blocked;
            Debug.LogWarning("Maintenance robot cannot reach charger with remaining battery.", this);
            yield break;
        }
        currentState = RobotState.MovingToCharger;
        yield return StartCoroutine(FollowPath(path, false));
        if (!collisionAvoidance.ReachedDestination)
        {
            currentState = RobotState.Blocked;
            yield break;
        }
        currentState = RobotState.Charging;
        while (battery < 100f)
        {
            battery = Mathf.MoveTowards(battery, 100f, Mathf.Max(0.01f, chargePerSecond) * Time.deltaTime);
            yield return null;
        }
        rechargeRequested = false;
    }

    IEnumerator FollowPath(List<Vector3> path, bool searchWhileMoving)
    {
        yield return StartCoroutine(collisionAvoidance.FollowPath(
            pathfinder, path, movementSpeed, rotationSpeed,
            distance => battery = Mathf.Max(0f, battery - distance * DrainRate),
            () =>
            {
                if (!searchWhileMoving) return false;
                if (LowBattery) { rechargeRequested = true; return true; }
                ScanForBrokenLights();
                return targetLight != null;
            },
            distance =>
            {
                if (distance * DrainRate <= battery + Epsilon) return true;
                currentState = RobotState.Blocked;
                rechargeRequested = true;
                return false;
            }
        ));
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
