using UnityEngine;
using System.Collections;
using System.Collections.Generic;

public class RobotController : MonoBehaviour
{
    public enum RobotState
    {
        Idle, MovingToCollection, Collecting, MovingToDelivery,
        Delivering, MovingToCharger, Charging, Blocked
    }

    [Header("References")]
    public AStarPathfinder pathfinder;
    public Transform collectionPoint;
    public Transform deliveryPoint;
    public Transform chargingPoint;
    public Transform[] palletLocations;

    [Header("Movement")]
    [Min(0.01f)] public float movementSpeed = 2f;
    [Min(1f)] public float rotationSpeed = 180f;
    [Min(0f)] public float collectionTime = 2f;
    [Min(0f)] public float deliveryTime = 2f;
    [Min(0.1f)] public float retryDelay = 2f;

    [Header("Battery (percentage)")]
    [SerializeField, Range(0f, 100f)] private float battery = 100f;
    [Range(0f, 100f)] public float lowBatteryThreshold = 25f;
    [Min(0f)] public float batteryDrainPerUnit = 1f;
    [Min(0.01f)] public float chargePerSecond = 20f;
    [Range(0f, 100f)] public float batteryReserve = 5f;

    [Header("Runtime")]
    [SerializeField] private RobotState currentState = RobotState.Idle;
    [SerializeField] private bool carryingPallet;
    [SerializeField] private string currentTask = "None";

    public float Battery => battery;
    public RobotState CurrentState => currentState;
    public bool CarryingPallet => carryingPallet;

    private const float Epsilon = 0.0001f;
    private bool chargeSucceeded;

    private void Start()
    {
        if (pathfinder == null || pathfinder.grid == null ||
            collectionPoint == null || deliveryPoint == null || chargingPoint == null)
        {
            Debug.LogError("Assign the pathfinder, grid, collection, delivery and charging points.", this);
            currentState = RobotState.Blocked;
            return;
        }

        battery = Mathf.Clamp(battery, 0f, 100f);
        SetCarrying(false);
        StartCoroutine(RunRobot());
    }

    private IEnumerator RunRobot()
    {
        while (true)
        {
            currentState = RobotState.Idle;
            currentTask = "None";

            // decide if can do another job before needing to recharge
            if (battery < 100f - Epsilon && battery <= lowBatteryThreshold)
            {
                yield return StartCoroutine(ChargeBattery());
                if (!chargeSucceeded) yield return new WaitForSeconds(retryDelay);
                continue;
            }

            // get a random pallet and job
            Transform pallet = RandomPallet();
            if (pallet == null)
            {
                yield return StartCoroutine(Blocked("Assign at least one pallet location."));
                continue;
            }

            bool inbound = Random.value < 0.5f;
            Transform pickup = inbound ? collectionPoint : pallet;
            Transform dropoff = inbound ? pallet : deliveryPoint;
            currentTask = pickup.name + " -> " + dropoff.name;

            // calculate if can do the job and reach the charger
            Vector3 start = transform.position;
            List<Vector3> pickupPath = FindRoute(start, pickup);
            if (pickupPath == null)
            {
                yield return StartCoroutine(Blocked("Cannot reach " + pickup.name));
                continue;
            }
            Vector3 pickupEnd = EndOfPath(start, pickupPath);
            List<Vector3> deliveryPath = FindRoute(pickupEnd, dropoff);
            if (deliveryPath == null)
            {
                yield return StartCoroutine(Blocked("Cannot reach " + dropoff.name));
                continue;
            }
            Vector3 deliveryEnd = EndOfPath(pickupEnd, deliveryPath);
            List<Vector3> returnPath = FindRoute(deliveryEnd, chargingPoint);
            if (returnPath == null)
            {
                yield return StartCoroutine(Blocked("No return route to the charger."));
                continue;
            }

            float totalDistance = PathLength(start, pickupPath) +
                                  PathLength(pickupEnd, deliveryPath) +
                                  PathLength(deliveryEnd, returnPath);
            float requiredBattery = totalDistance * DrainRate + Mathf.Clamp(batteryReserve, 0f, 100f);

            if (battery + Epsilon < requiredBattery)
            {
                if (battery < 100f - Epsilon)
                {
                    yield return StartCoroutine(ChargeBattery());
                    if (!chargeSucceeded) yield return new WaitForSeconds(retryDelay);
                }
                else
                {
                    yield return StartCoroutine(Blocked("Job exceeds battery capacity: " + currentTask));
                }

                continue;
            }

            Debug.Log("New job: " + currentTask, this);
            currentState = RobotState.MovingToCollection;
            yield return StartCoroutine(FollowPath(pickupPath));

            currentState = RobotState.Collecting;
            yield return new WaitForSeconds(Mathf.Max(0f, collectionTime));
            SetCarrying(true);
            Debug.Log("Pallet collected from " + pickup.name, this);

            currentState = RobotState.MovingToDelivery;
            yield return StartCoroutine(FollowPath(deliveryPath));

            currentState = RobotState.Delivering;
            yield return new WaitForSeconds(Mathf.Max(0f, deliveryTime));
            SetCarrying(false);
            Debug.Log("Pallet delivered to " + dropoff.name, this);

            currentState = RobotState.Idle;
            yield return new WaitForSeconds(1f);
        }
    }

    private Transform RandomPallet()
    {
        if (palletLocations == null || palletLocations.Length == 0) return null;
        Transform selected = null;
        int count = 0;
        foreach (Transform pallet in palletLocations)
        {
            if (pallet == null) continue;
            count++;
            if (Random.Range(0, count) == 0) selected = pallet;
        }
        return selected;
    }

    private IEnumerator ChargeBattery()
    {
        chargeSucceeded = false;
        currentTask = "Recharge";
        Vector3 start = transform.position;
        List<Vector3> route = FindRoute(start, chargingPoint);
        if (route == null)
        {
            currentState = RobotState.Blocked;
            Debug.LogWarning("Cannot find a route to the charging point.", this);
            yield break;
        }

        float travelCost = PathLength(start, route) * DrainRate;
        if (travelCost > battery + Epsilon)
        {
            currentState = RobotState.Blocked;
            Debug.LogWarning("Not enough battery to reach the charging point.", this);
            yield break;
        }

        currentState = RobotState.MovingToCharger;
        yield return StartCoroutine(FollowPath(route));

        currentState = RobotState.Charging;
        Debug.Log("Charging battery...", this);
        while (battery < 100f)
        {
            battery = Mathf.MoveTowards(battery, 100f,
                Mathf.Max(0.01f, chargePerSecond) * Time.deltaTime);
            yield return null;
        }
        chargeSucceeded = true;
        Debug.Log("Battery fully charged!", this);
    }

    private float DrainRate => Mathf.Max(0f, batteryDrainPerUnit);

    private List<Vector3> FindRoute(Vector3 start, Transform destination)
    {
        // check if route is valid/in bounds
        if (destination == null) return null;
        if (!InsideGrid(start) || !InsideGrid(destination.position)) return null;
        return pathfinder.FindPath(start, destination.position);
    }

    private bool InsideGrid(Vector3 point)
    {
        GridManager grid = pathfinder.grid;
        Vector3 offset = point - grid.transform.position;
        return Mathf.Abs(offset.x) <= grid.gridWorldSize.x * 0.5f &&
               Mathf.Abs(offset.z) <= grid.gridWorldSize.y * 0.5f;
    }

    private Vector3 GroundPosition(Vector3 point)
    {
        return new Vector3(point.x, transform.position.y, point.z);
    }

    private Vector3 EndOfPath(Vector3 start, List<Vector3> path)
    {
        return path.Count == 0 ? start : GroundPosition(path[path.Count - 1]);
    }

    private float PathLength(Vector3 start, List<Vector3> path)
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

    private IEnumerator FollowPath(List<Vector3> path)
    {
        foreach (Vector3 waypoint in path)
        {
            Vector3 target = GroundPosition(waypoint);
            while (transform.position != target)
            {
                Vector3 before = transform.position;
                Vector3 direction = target - before;
                if (direction.sqrMagnitude > Epsilon * Epsilon)
                {
                    Quaternion facing = Quaternion.LookRotation(direction);
                    transform.rotation = Quaternion.RotateTowards(transform.rotation,
                        facing, Mathf.Max(1f, rotationSpeed) * Time.deltaTime);
                }

                transform.position = Vector3.MoveTowards(before, target,
                    Mathf.Max(0.01f, movementSpeed) * Time.deltaTime);
                float distanceMoved = Vector3.Distance(before, transform.position);
                battery = Mathf.Clamp(battery - distanceMoved * DrainRate, 0f, 100f);
                yield return null;
            }
        }
    }

    private void SetCarrying(bool value)
    {
        carryingPallet = value;
    }

    private IEnumerator Blocked(string message)
    {
        currentState = RobotState.Blocked;
        Debug.LogWarning(message, this);
        yield return new WaitForSeconds(Mathf.Max(0.1f, retryDelay));
    }
}
