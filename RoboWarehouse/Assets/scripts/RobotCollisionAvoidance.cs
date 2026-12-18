using UnityEngine;
using System.Collections;
using System.Collections.Generic;

[DisallowMultipleComponent]
public class RobotCollisionAvoidance : MonoBehaviour
{
    [Min(0.01f)] public float detectionRadius = 0.6f;
    [Min(0.1f)] public float replanInterval = 0.5f;
    public bool logBlockedMovement = true;
    [SerializeField] private bool isWaiting;
    public bool IsWaiting => isWaiting;
    public bool ReachedDestination { get; private set; }

    private static readonly HashSet<RobotCollisionAvoidance> robots =
        new HashSet<RobotCollisionAvoidance>();

    void OnEnable() { robots.Add(this); }
    void OnDisable() { robots.Remove(this); }
    static Vector2 Flat(Vector3 v) { return new Vector2(v.x, v.z); }

    public bool CanMoveTo(Vector3 position) { return CanTraverse(transform.position, position); }

    public bool CanTraverse(Vector3 from, Vector3 to)
    {
        Vector2 start = Flat(from), end = Flat(to), movement = end - start;
        if (movement.sqrMagnitude < 1e-12f) return true;
        foreach (RobotCollisionAvoidance other in robots)
        {
            if (other == null || other == this || !other.isActiveAndEnabled) continue;
            Vector2 centre = Flat(other.transform.position);
            float clearance = Mathf.Max(0.01f, detectionRadius) + Mathf.Max(0.01f, other.detectionRadius);
            float squared = clearance * clearance;
            Vector2 offset = start - centre;
            if (offset.sqrMagnitude < squared && Vector2.Dot(offset, movement) >= 0f &&
                (end - centre).sqrMagnitude > offset.sqrMagnitude) continue;
            float t = Mathf.Clamp01(Vector2.Dot(centre - start, movement) / movement.sqrMagnitude);
            if ((start + movement * t - centre).sqrMagnitude < squared) return false;
        }
        return true;
    }

    public IEnumerator FollowPath(AStarPathfinder pathfinder, List<Vector3> path,
        float movementSpeed, float rotationSpeed, System.Action<float> onMoved = null,
        System.Func<bool> shouldStop = null, System.Func<float, bool> canSpendDistance = null)
    {
        ReachedDestination = false;
        isWaiting = false;
        RobotStatusDisplay display = GetComponent<RobotStatusDisplay>();
        if (path == null)
        {
            if (display != null) display.ClearRoute();
            yield break;
        }
        if (path.Count == 0)
        {
            ReachedDestination = true;
            if (display != null)
            {
                display.SetRoute(path, 0, transform.position);
                display.FinishRoute();
            }
            yield break;
        }

        Vector3 destination = path[path.Count - 1];
        List<Vector3> currentPath = new List<Vector3>(path);
        int index = 0;
        float nextReplan = 0f;
        if (display != null) display.SetRoute(currentPath, index, destination);

        while (index < currentPath.Count)
        {
            if (shouldStop != null && shouldStop())
            {
                isWaiting = false;
                if (display != null) display.ClearRoute();
                yield break;
            }

            Vector3 before = transform.position;
            Vector3 target = currentPath[index];
            target.y = before.y;
            if (Vector3.Distance(before, target) < 0.001f)
            {
                index++;
                if (display != null) display.SetWaypoint(index);
                continue;
            }

            Vector3 next = Vector3.MoveTowards(before, target, Mathf.Max(0.01f, movementSpeed) * Time.deltaTime);
            if (!CanMoveTo(next))
            {
                isWaiting = true;
                if (display != null) display.SetWaiting(true);
                if (Time.time >= nextReplan)
                {
                    nextReplan = Time.time + Mathf.Max(0.1f, replanInterval);
                    List<Vector3> newPath = pathfinder.FindPath(before, destination, CanTraverse);
                    if (newPath != null && newPath.Count == 0 && CanTraverse(before, destination))
                        newPath.Add(destination);
                    if (newPath != null && newPath.Count > 0)
                    {
                        currentPath = new List<Vector3>(newPath);
                        index = 0;
                        if (display != null) display.SetRoute(currentPath, index, destination);
                        if (logBlockedMovement) Debug.Log(name + " recalculated its path.", this);
                    }
                    else if (logBlockedMovement) Debug.Log(name + " waiting for a clear path.", this);
                }
                yield return null;
                continue;
            }

            isWaiting = false;
            if (display != null) display.SetWaiting(false);
            float distance = Vector3.Distance(before, next);
            if (canSpendDistance != null && !canSpendDistance(distance))
            {
                if (display != null) display.ClearRoute();
                yield break;
            }

            Vector3 direction = target - before;
            if (direction.sqrMagnitude > 0.000001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation,
                    Quaternion.LookRotation(direction), Mathf.Max(1f, rotationSpeed) * Time.deltaTime);
            transform.position = next;
            onMoved?.Invoke(distance);
            yield return null;
        }

        ReachedDestination = true;
        isWaiting = false;
        if (display != null) display.FinishRoute();
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = isWaiting ? Color.red : Color.cyan;
        Vector3 previous = transform.position + Vector3.right * detectionRadius;
        for (int i = 1; i <= 48; i++)
        {
            float angle = i * Mathf.PI * 2f / 48f;
            Vector3 next = transform.position +
                new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * detectionRadius;
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
    }
}
