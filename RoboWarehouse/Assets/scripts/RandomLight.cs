using UnityEngine;

[RequireComponent(typeof(Renderer))]
public class RandomLight : MonoBehaviour
{
    [Header("Materials")]
    public Material LightOn;
    public Material LightOff;

    [Header("Light State")]
    public bool isBroken = false;

    [Header("Random Breakdown Settings")]
    public float minBreakTime = 2f;
    public float maxBreakTime = 30f;

    private Renderer objectRenderer;
    private float breakTimer;

    void Awake()
    {
        objectRenderer = GetComponent<Renderer>();

        UpdateLight();
        ResetBreakTimer();
    }

    void Update()
    {
        if (isBroken)
            return;

        breakTimer -= Time.deltaTime;

        if (breakTimer <= 0f)
        {
            BreakLight();
        }
    }

    private void ResetBreakTimer()
    {
        breakTimer = Random.Range(minBreakTime, maxBreakTime);
    }

    private void UpdateLight()
    {
        objectRenderer.sharedMaterial =
            isBroken ? LightOff : LightOn;
    }

    public void RepairLight()
    {
        isBroken = false;

        UpdateLight();
        ResetBreakTimer();

        Debug.Log(gameObject.name + " has been repaired!");
    }

    public void BreakLight()
    {
        isBroken = true;

        UpdateLight();

        Debug.Log(gameObject.name + " has broken!");
    }
}