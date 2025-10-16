using UnityEngine;

public class Interaction : MonoBehaviour
{
    public GameObject selectedObject;
    public TerrainGenerator terrainGenerator; // Reference to the terrain generator
    public float interactionRange = 10f; // Maximum interaction distance
    
    [Header("Block Outline Settings")]
    public Material outlineMaterial; // Assign a transparent/wireframe material
    public Color outlineColor = Color.yellow;
    
    private GameObject blockOutline; // The outline object
    private Vector3 currentTargetBlock = Vector3.zero;
    private bool hasValidTarget = false;
    private float lastClickTime = 0f;
    private float clickCooldown = 0.1f; // Prevent multiple breaks per click

    [Header("Voxel Alignment")]
    [Tooltip("If your blocks are centered at integer coordinates (common), keep this ON. If they are anchored at lower corners (less common), turn this OFF.")]
    public bool centeredBlocks = true;

    [Header("Debugging")]
    public bool debugLogs = false;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        // Auto-find terrain generator if not assigned
        if (terrainGenerator == null)
        {
            terrainGenerator = FindObjectOfType<TerrainGenerator>();
        }

        if (terrainGenerator == null)
        {
            Debug.LogWarning("Interaction: No TerrainGenerator found! Block breaking will not work.");
        }
        
        // Create block outline object
        CreateBlockOutline();
    }

    // Update is called once per frame
    void Update()
    {
    // Update block targeting and outline every frame using voxel raycast
    UpdateBlockTargeting();
    Vector3 confirmedTargetThisFrame = currentTargetBlock;
    bool hadValidTargetThisFrame = hasValidTarget;

        bool leftClickPressed = Input.GetMouseButtonDown(0);
        bool rightClickPressed = Input.GetMouseButtonDown(1);
        bool gPressed = Input.GetKeyDown(KeyCode.G);

    if (leftClickPressed || rightClickPressed || gPressed)
        {
            // If G is pressed, try to select object under crosshair (non-terrain utility)
            if (gPressed)
            {
                RaycastHit pickHit;
                if (Physics.Raycast(new Ray(Camera.main.transform.position, Camera.main.transform.forward), out pickHit, interactionRange))
                {
                    selectedObject = pickHit.transform.gameObject;
                    Debug.Log("Selected object: " + selectedObject.name);
                }
            }

            // Left click: break exactly one targeted block (only the highlighted one)
            if (leftClickPressed && Time.time > lastClickTime + clickCooldown)
            {
                lastClickTime = Time.time; // debounce

                if (terrainGenerator != null && hadValidTargetThisFrame && terrainGenerator.IsBlockAt(confirmedTargetThisFrame))
                {
                    if (debugLogs)
                    {
                        Debug.Log($"Breaking highlighted block: {confirmedTargetThisFrame}");
                    }
                    bool success = terrainGenerator.BreakBlock(confirmedTargetThisFrame);
                    if (success)
                    {
                        hasValidTarget = false;
                        blockOutline.SetActive(false);
                    }
                }
            }

            // Right click: place block aligned to grid at neighbor empty cell
            if (rightClickPressed && terrainGenerator != null)
            {
                Vector3Int hitBlock;
                Vector3Int placePos;
                if (VoxelRaycast(Camera.main.transform.position, Camera.main.transform.forward, interactionRange, out hitBlock, out placePos))
                {
                    // placePos is guaranteed empty by our raycast; ensure not occupied
                    if (!terrainGenerator.IsBlockAt(placePos))
                    {
                        GameObject prefabToPlace = GetPlacePrefab();
                        terrainGenerator.PlaceBlock(placePos, prefabToPlace);
                    }
                }
            }
        }
    }

    // Only allow placing known block prefabs; fallback to grass if selection is invalid
    GameObject GetPlacePrefab()
    {
        if (selectedObject == terrainGenerator.dirtPrefab ||
            selectedObject == terrainGenerator.stonePrefab ||
            selectedObject == terrainGenerator.grassBlockPrefab ||
            selectedObject == terrainGenerator.bedrockPrefab)
        {
            return selectedObject;
        }
        return terrainGenerator.grassBlockPrefab;
    }

    bool IsTerrainObject(GameObject obj)
    {
        // Check if this object is part of the terrain system
        // Look for combined mesh names or check if it's a child of a chunk
        return obj.name.StartsWith("Combined_") ||
               obj.name.StartsWith("Chunk_") ||
               (obj.transform.parent != null && obj.transform.parent.name.StartsWith("Chunk_"));
    }

    void CreateBlockOutline()
    {
        // Create a wireframe cube for the block outline
        blockOutline = GameObject.CreatePrimitive(PrimitiveType.Cube);
        blockOutline.name = "BlockOutline";
        
        // Remove the collider since we don't want it to interfere
        Destroy(blockOutline.GetComponent<Collider>());
        
        // Set up the material
        Renderer renderer = blockOutline.GetComponent<Renderer>();
        if (outlineMaterial != null)
        {
            renderer.material = outlineMaterial;
        }
        else
        {
            // Create a wireframe/outline material
            Material outlineMat = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse"));
            outlineMat.color = new Color(outlineColor.r, outlineColor.g, outlineColor.b, 0.8f);
            renderer.material = outlineMat;
        }
        
        // Make it exactly 1 unit (same size as blocks) with tiny offset to prevent z-fighting
        blockOutline.transform.localScale = Vector3.one * 1.001f;
        
        // Ensure it renders on top and is visible from all angles
        renderer.material.renderQueue = 3000;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        
        // Start hidden
        blockOutline.SetActive(false);
    }

    void UpdateBlockTargeting()
    {
        if (terrainGenerator == null)
        {
            hasValidTarget = false;
            blockOutline.SetActive(false);
            return;
        }

        Vector3Int hitBlock;
        Vector3Int placePos;
        if (VoxelRaycast(Camera.main.transform.position, Camera.main.transform.forward, interactionRange, out hitBlock, out placePos))
        {
            currentTargetBlock = new Vector3(hitBlock.x, hitBlock.y, hitBlock.z);
            hasValidTarget = true;
            blockOutline.transform.position = currentTargetBlock; // exact grid, no 0.5 offset
            blockOutline.SetActive(true);
            if (debugLogs)
            {
                Debug.Log($"Targeting block: {currentTargetBlock} (place at: {placePos})");
            }
        }
        else
        {
            hasValidTarget = false;
            blockOutline.SetActive(false);
        }
    }

    // 3D DDA voxel raycast: returns first solid block and the last empty position before it (for placement)
    bool VoxelRaycast(Vector3 origin, Vector3 direction, float maxDistance, out Vector3Int hitBlock, out Vector3Int placePosition)
    {
        // Center-indexed DDA: block centers are integers, boundaries at half-integers
        direction = direction.normalized;
        float epsilon = 0.0001f;
        origin += direction * epsilon;

        Vector3 pos = origin;
        Vector3Int voxel = centeredBlocks
            ? new Vector3Int(
                Mathf.RoundToInt(pos.x),
                Mathf.RoundToInt(pos.y),
                Mathf.RoundToInt(pos.z))
            : new Vector3Int(
                Mathf.FloorToInt(pos.x),
                Mathf.FloorToInt(pos.y),
                Mathf.FloorToInt(pos.z));

        Vector3Int step = new Vector3Int(
            direction.x > 0 ? 1 : (direction.x < 0 ? -1 : 0),
            direction.y > 0 ? 1 : (direction.y < 0 ? -1 : 0),
            direction.z > 0 ? 1 : (direction.z < 0 ? -1 : 0)
        );

        float invDx = Mathf.Abs(direction.x) > 1e-6f ? 1f / direction.x : 0f;
        float invDy = Mathf.Abs(direction.y) > 1e-6f ? 1f / direction.y : 0f;
        float invDz = Mathf.Abs(direction.z) > 1e-6f ? 1f / direction.z : 0f;

        // Distance to next half-integer boundary from current pos along each axis
        float boundaryX = float.PositiveInfinity;
        float boundaryY = float.PositiveInfinity;
        float boundaryZ = float.PositiveInfinity;
        if (step.x != 0)
            boundaryX = centeredBlocks ? (voxel.x + 0.5f * step.x) : (voxel.x + (step.x > 0 ? 1f : 0f));
        if (step.y != 0)
            boundaryY = centeredBlocks ? (voxel.y + 0.5f * step.y) : (voxel.y + (step.y > 0 ? 1f : 0f));
        if (step.z != 0)
            boundaryZ = centeredBlocks ? (voxel.z + 0.5f * step.z) : (voxel.z + (step.z > 0 ? 1f : 0f));

        float tMaxX = step.x != 0 ? (boundaryX - pos.x) * invDx : float.PositiveInfinity;
        float tMaxY = step.y != 0 ? (boundaryY - pos.y) * invDy : float.PositiveInfinity;
        float tMaxZ = step.z != 0 ? (boundaryZ - pos.z) * invDz : float.PositiveInfinity;

        float tDeltaX = step.x != 0 ? Mathf.Abs(invDx) : float.PositiveInfinity;
        float tDeltaY = step.y != 0 ? Mathf.Abs(invDy) : float.PositiveInfinity;
        float tDeltaZ = step.z != 0 ? Mathf.Abs(invDz) : float.PositiveInfinity;

        float traveled = 0f;
        Vector3Int lastEmpty = voxel;

        // If starting inside a block center-indexed
        if (terrainGenerator.IsBlockAt(new Vector3(voxel.x, voxel.y, voxel.z)))
        {
            hitBlock = voxel;
            placePosition = voxel - step; // place on the face we approached from
            return true;
        }

        while (traveled <= maxDistance)
        {
            // Decide which axis to step along next
            if (tMaxX < tMaxY)
            {
                if (tMaxX < tMaxZ)
                {
                    lastEmpty = voxel;
                    voxel.x += step.x;
                    traveled = tMaxX;
                    tMaxX += tDeltaX;
                }
                else
                {
                    lastEmpty = voxel;
                    voxel.z += step.z;
                    traveled = tMaxZ;
                    tMaxZ += tDeltaZ;
                }
            }
            else
            {
                if (tMaxY < tMaxZ)
                {
                    lastEmpty = voxel;
                    voxel.y += step.y;
                    traveled = tMaxY;
                    tMaxY += tDeltaY;
                }
                else
                {
                    lastEmpty = voxel;
                    voxel.z += step.z;
                    traveled = tMaxZ;
                    tMaxZ += tDeltaZ;
                }
            }

            if (traveled > maxDistance)
                break;

            if (terrainGenerator.IsBlockAt(new Vector3(voxel.x, voxel.y, voxel.z)))
            {
                hitBlock = voxel;
                placePosition = lastEmpty;
                return true;
            }
        }

        hitBlock = default;
        placePosition = default;
        return false;
    }
}