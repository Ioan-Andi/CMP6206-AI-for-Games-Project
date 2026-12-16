
using UnityEngine;
using System.Collections;
using System.Collections.Generic;

[DisallowMultipleComponent]
public class RobotCollisionAvoidance : MonoBehaviour
{
    [Header("Collision Avoidance")]
    [Min(0.01f)] public float detectionRadius = 0.6f;
    [Min(0.1f)] public float replanInterval = 0.5f;
    public bool logBlockedMovement = true;

    [Header("Runtime")]
    [SerializeField] private bool isWaiting;

    private static readonly HashSet<RobotCollisionAvoidance> robots =
        new HashSet<RobotCollisionAvoidance>();

    private void OnEnable()
    {
        robots.Add(this);
    }

    private void OnDisable()
    {
        robots.Remove(this);
    }

    private static Vector2 Flat(Vector3 point)
    {
        return new Vector2(point.x, point.z);
    }

    public bool CanMoveTo(Vector3 nextPosition)
    {
        return CanTraverse(transform.position, nextPosition);
    }

    public bool CanTraverse(Vector3 from, Vector3 to)
    {
        Vector2 start = Flat(from);
        Vector2 end = Flat(to);
        Vector2 movement = end - start;

        if (movement.sqrMagnitude < 0.000000000001f)
            return true;

        foreach (RobotCollisionAvoidance other in robots)
        {
            if (other == null || other == this ||
                !other.isActiveAndEnabled)
                continue;

            Vector2 centre = Flat(other.transform.position);

            float clearance =
                detectionRadius + other.detectionRadius;

            float clearanceSquared = clearance * clearance;

            Vector2 offset = start - centre;

            // Allow robots that are overlapping to move apart.
            if (offset.sqrMagnitude < clearanceSquared &&
                Vector2.Dot(offset, movement) >= 0f &&
                (end - centre).sqrMagnitude > offset.sqrMagnitude)
            {
                continue;
            }

            // Check the entire movement segment.
            float t = Mathf.Clamp01(
                Vector2.Dot(centre - start, movement) /
                movement.sqrMagnitude
            );

            Vector2 closest = start + movement * t;

            if ((closest - centre).sqrMagnitude < clearanceSquared)
                return false;
        }

        return true;
    }

    public IEnumerator FollowPath(
        AStarPathfinder pathfinder,
        List<Vector3> path,
        float movementSpeed,
        float rotationSpeed,
        System.Action<float> onMoved = null,
        System.Func<bool> shouldStop = null)
    {
        isWaiting = false;

        if (path == null || path.Count == 0)
            yield break;

        // Remember the original destination.
        Vector3 destination = path[path.Count - 1];

        List<Vector3> currentPath = new List<Vector3>(path);

        int waypointIndex = 0;
        float nextReplanTime = 0f;

        while (waypointIndex < currentPath.Count)
        {
            // Allows the maintenance robot to interrupt its patrol.
            if (shouldStop != null && shouldStop())
            {
                isWaiting = false;
                yield break;
            }

            Vector3 target = currentPath[waypointIndex];
            target.y = transform.position.y;

            Vector3 before = transform.position;

            if (Vector3.Distance(before, target) < 0.001f)
            {
                waypointIndex++;
                continue;
            }

            Vector3 nextPosition = Vector3.MoveTowards(
                before,
                target,
                Mathf.Max(0.01f, movementSpeed) * Time.deltaTime
            );

            // Another robot is blocking movement.
            if (!CanMoveTo(nextPosition))
            {
                isWaiting = true;

                if (Time.time >= nextReplanTime)
                {
                    nextReplanTime = Time.time +
                        Mathf.Max(0.1f, replanInterval);

                    // Recalculate a path around other robots.
                    List<Vector3> newPath = pathfinder.FindPath(
                        transform.position,
                        destination,
                        CanTraverse
                    );

                    if (newPath != null && newPath.Count == 0)
                    {
                        if (CanTraverse(transform.position, destination))
                            newPath.Add(destination);
                    }

                    if (newPath != null && newPath.Count > 0)
                    {
                        currentPath = new List<Vector3>(newPath);
                        waypointIndex = 0;

                        if (logBlockedMovement)
                            Debug.Log(name + " recalculated its path.", this);
                    }
                    else
                    {
                        if (logBlockedMovement)
                            Debug.Log(name + " waiting for a clear path.", this);
                    }
                }

                yield return null;
                continue;
            }

            isWaiting = false;

            // Rotate towards the next waypoint.
            Vector3 direction = target - before;

            if (direction.sqrMagnitude > 0.000001f)
            {
                Quaternion facing =
                    Quaternion.LookRotation(direction);

                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation,
                    facing,
                    rotationSpeed * Time.deltaTime
                );
            }

            // Move.
            transform.position = nextPosition;

            // Report distance travelled for battery consumption.
            float distanceTravelled =
                Vector3.Distance(before, transform.position);

            onMoved?.Invoke(distanceTravelled);

            yield return null;
        }

        isWaiting = false;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = isWaiting ? Color.red : Color.cyan;

        Vector3 previous = transform.position +
            Vector3.right * detectionRadius;

        for (int i = 1; i <= 48; i++)
        {
            float angle = i * Mathf.PI * 2f / 48f;

            Vector3 next = transform.position +
                new Vector3(
                    Mathf.Cos(angle),
                    0f,
                    Mathf.Sin(angle)
                ) * detectionRadius;

            Gizmos.DrawLine(previous, next);
            previous = next;
        }
    }
}
