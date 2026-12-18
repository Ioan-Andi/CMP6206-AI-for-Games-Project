using UnityEngine;
using System.Collections;
using System.Collections.Generic;

[RequireComponent(typeof(RobotCollisionAvoidance))]
public class CleaningRobot : MonoBehaviour
{
    public enum RobotState { ChoosingDestination, Cleaning, Waiting, MovingToCharger, Charging, Blocked }

    [Header("References")]
    public AStarPathfinder pathfinder;
    public Transform chargingPoint;

    [Header("Roaming")]
    [Min(0.01f)] public float movementSpeed = 1.2f;
    [Min(1f)] public float rotationSpeed = 180f;
    [Min(0.1f)] public float minimumTravelDistance = 2f;
    [Min(0.1f)] public float roamRadius = 12f;
    [Min(1)] public int pathAttempts = 12;
    [Min(0.1f)] public float blockedTimeout = 3f;
    [Min(0f)] public float pauseBetweenRoutes = 0.3f;

    [Header("Keep stopping points clear")]
    public Transform[] avoidPoints;
    [Min(0f)] public float avoidRadius = 2f;

    [Header("Battery")]
    [SerializeField, Range(0f, 100f)] private float battery = 100f;
    [Range(0f, 99f)] public float lowBatteryThreshold = 25f;
    [Min(0f)] public float batteryDrainPerUnit = 1f;
    [Min(0.01f)] public float chargePerSecond = 20f;
    [Range(0f, 100f)] public float batteryReserve = 5f;

    [Header("Runtime")]
    [SerializeField] private RobotState currentState;
    [SerializeField] private Vector3 destination;

    public float Battery => chargingPoint == null ? 100f : battery;
    public RobotState CurrentState => currentState;
    private RobotCollisionAvoidance avoidance;
    private RobotStatusDisplay display;
    private float Drain => Mathf.Max(0f, batteryDrainPerUnit);
    private bool rechargeRequested;

    private void Start()
    {
        avoidance = GetComponent<RobotCollisionAvoidance>();
        display = GetComponent<RobotStatusDisplay>();

        if (pathfinder == null || pathfinder.grid == null)
        {
            currentState = RobotState.Blocked;
            Debug.LogError("Assign AStarPathfinder and GridManager.", this);
            return;
        }

        battery = Mathf.Clamp(battery, 0f, 100f);
        StartCoroutine(Roam());
    }

    private IEnumerator Roam()
    {
        while (true)
        {
            if (chargingPoint != null &&
                (rechargeRequested || battery <= lowBatteryThreshold))
            {
                yield return StartCoroutine(Charge());
                if (rechargeRequested)
                    yield return new WaitForSeconds(1f);
                continue;
            }

            currentState = RobotState.ChoosingDestination;
            List<Vector3> route = PickRandomRoute();

            if (route == null)
            {
                if (chargingPoint != null && battery < 99.99f)
                    rechargeRequested = true;
                else
                    currentState = RobotState.Blocked;

                yield return new WaitForSeconds(0.5f);
                continue;
            }

            destination = route[route.Count - 1];
            currentState = RobotState.Cleaning;
            yield return StartCoroutine(Travel(route));

            if (display != null) display.ClearRoute();
            currentState = RobotState.Waiting;
            yield return new WaitForSeconds(Mathf.Max(0.02f, pauseBetweenRoutes));
        }
    }

    private List<Vector3> PickRandomRoute()
    {
        List<Node> candidates = new List<Node>();
        foreach (Node node in pathfinder.grid.GetAllNodes())
        {
            if (!node.walkable) continue;

            float distance = DistanceXZ(transform.position, node.worldPosition);
            if (distance < minimumTravelDistance || distance > roamRadius) continue;
            if (NearAvoidPoint(node.worldPosition)) continue;

            candidates.Add(node);
        }

        for (int attempt = 0;
            attempt < Mathf.Max(1, pathAttempts) && candidates.Count > 0;
            attempt++)
        {
            int index = Random.Range(0, candidates.Count);
            Node target = candidates[index];
            candidates.RemoveAt(index);

            List<Vector3> path = pathfinder.FindPath(
                transform.position, target.worldPosition, avoidance.CanTraverse);

            if (path == null || path.Count == 0) continue;

            if (chargingPoint != null)
            {
                Vector3 end = path[path.Count - 1];
                List<Vector3> back = pathfinder.FindPath(end, chargingPoint.position);
                if (back == null) continue;

                float cost = (PathLength(transform.position, path) +
                              PathLength(end, back)) * Drain + batteryReserve;

                if (cost > battery) continue;
            }

            return path;
        }

        return null;
    }

    private bool NearAvoidPoint(Vector3 point)
    {
        if (chargingPoint != null &&
            DistanceXZ(point, chargingPoint.position) < avoidRadius)
            return true;

        if (avoidPoints == null) return false;
        foreach (Transform marker in avoidPoints)
        {
            if (marker != null && DistanceXZ(point, marker.position) < avoidRadius)
                return true;
        }

        return false;
    }

    private IEnumerator Travel(List<Vector3> path)
    {
        float blockedSince = -1f;

        yield return StartCoroutine(avoidance.FollowPath(
            pathfinder,
            path,
            movementSpeed,
            rotationSpeed,

            distance =>
            {
                if (chargingPoint != null)
                    battery = Mathf.Max(0f, battery - distance * Drain);
            },

            () =>
            {
                if (!avoidance.IsWaiting)
                {
                    blockedSince = -1f;
                    return false;
                }

                if (blockedSince < 0f) blockedSince = Time.time;
                return Time.time - blockedSince >= Mathf.Max(0.1f, blockedTimeout);
            },

            distance =>
            {
                if (chargingPoint == null || distance * Drain <= battery + 0.0001f)
                    return true;

                rechargeRequested = true;
                currentState = RobotState.Blocked;
                return false;
            }
        ));
    }

    private IEnumerator Charge()
    {
        rechargeRequested = true;
        destination = chargingPoint.position;
        currentState = RobotState.MovingToCharger;

        List<Vector3> path = pathfinder.FindPath(
            transform.position, chargingPoint.position, avoidance.CanTraverse);

        if (path == null || PathLength(transform.position, path) * Drain > battery + 0.0001f)
        {
            currentState = RobotState.Blocked;
            Debug.LogWarning("Cleaning robot cannot reach its charger.", this);
            yield break;
        }

        yield return StartCoroutine(Travel(path));
        if (!avoidance.ReachedDestination)
        {
            currentState = RobotState.Blocked;
            yield break;
        }

        currentState = RobotState.Charging;
        while (battery < 100f)
        {
            battery = Mathf.MoveTowards(battery, 100f,
                Mathf.Max(0.01f, chargePerSecond) * Time.deltaTime);
            yield return null;
        }

        rechargeRequested = false;
        if (display != null) display.ClearRoute();
    }

    private void LateUpdate()
    {
        if (display == null) return;
        string status = currentState == RobotState.Cleaning ? "Cleaning floor" :
                        currentState == RobotState.MovingToCharger ? "Going to charger" :
                        currentState == RobotState.ChoosingDestination ? "Choosing area" :
                        currentState.ToString();

        display.SetStatus(status, Battery);

        if (currentState == RobotState.Cleaning)
            display.SetDestinationName("Random cleaning area");
        else if ((currentState == RobotState.MovingToCharger || currentState == RobotState.Charging) &&
                 chargingPoint != null)
            display.SetDestinationName(chargingPoint.name);
        else
            display.SetDestinationName("");
    }

    private static float DistanceXZ(Vector3 a, Vector3 b)
    {
        a.y = b.y = 0f;
        return Vector3.Distance(a, b);
    }

    private static float PathLength(Vector3 start, List<Vector3> path)
    {
        float distance = 0f;
        foreach (Vector3 point in path)
        {
            distance += DistanceXZ(start, point);
            start = point;
        }
        return distance;
    }
}
