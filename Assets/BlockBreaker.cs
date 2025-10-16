using UnityEngine;

public class BlockBreaker : MonoBehaviour
{
    [Header("Enable (off by default)")]
    [Tooltip("Legacy breaker. Leave OFF when using Interaction.cs to avoid double-breaking.")]
    public bool enableBlockBreaker = false;
    [Header("Block Breaking Settings")]
    public TerrainGenerator terrainGenerator;
    public KeyCode breakKey = KeyCode.Mouse0; // Left mouse button
    public float breakRange = 10f; // Maximum distance to break blocks
    public LayerMask terrainLayerMask = -1; // Which layers to consider for terrain
    
    [Header("UI Feedback")]
    public GameObject crosshair; // Optional crosshair UI element
    
    void Start()
    {
        // Auto-find terrain generator if not assigned
        if (terrainGenerator == null)
        {
            terrainGenerator = FindObjectOfType<TerrainGenerator>();
        }
        
        if (terrainGenerator == null)
        {
            Debug.LogError("BlockBreaker: No TerrainGenerator found! Please assign one in the inspector.");
        }
    }
    
    void Update()
    {
        if (!enableBlockBreaker) return; // disabled by default to avoid interfering with Interaction.cs
        if (terrainGenerator == null) return;
        
        // Check for block breaking input
        if (Input.GetKeyDown(breakKey))
        {
            TryBreakBlock();
        }
        
        // Optional: Show what block we're looking at
        if (crosshair != null)
        {
            UpdateCrosshair();
        }
    }
    
    void TryBreakBlock()
    {
        // Cast a ray from the camera center
        Ray ray = Camera.main.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0));
        RaycastHit hit;
        
        // Perform the raycast
        if (Physics.Raycast(ray, out hit, breakRange, terrainLayerMask))
        {
            // Check if we hit terrain (combined mesh or individual block)
            if (hit.collider != null)
            {
                // More reliable block position calculation
                Vector3 hitPoint = hit.point;
                Vector3 normal = hit.normal;
                
                // Move the hit point slightly away from the surface to ensure we're inside the block
                Vector3 insidePoint = hitPoint - normal * 0.01f;
                
                // Calculate exact block coordinates
                Vector3 blockPosition = new Vector3(
                    Mathf.FloorToInt(insidePoint.x),
                    Mathf.FloorToInt(insidePoint.y),
                    Mathf.FloorToInt(insidePoint.z)
                );
                
                Debug.Log($"Trying to break block at: {blockPosition}, hit point: {hitPoint}, normal: {normal}");
                
                // First check if there's actually a block at this position
                if (terrainGenerator.IsBlockAt(blockPosition))
                {
                    bool success = terrainGenerator.BreakBlock(blockPosition);
                    
                    if (success)
                    {
                        Debug.Log($"Successfully broke block at position: {blockPosition}");
                    }
                    else
                    {
                        Debug.Log($"Failed to break block at position: {blockPosition}");
                    }
                }
                else
                {
                    Debug.Log($"No block found at calculated position: {blockPosition}");
                }
            }
        }
    }
    
    void UpdateCrosshair()
    {
        // Cast a ray to see if we're looking at a breakable block
        Ray ray = Camera.main.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0));
        RaycastHit hit;
        
        bool lookingAtBlock = Physics.Raycast(ray, out hit, breakRange, terrainLayerMask);
        
        if (lookingAtBlock && terrainGenerator != null)
        {
            // Use the same reliable calculation as TryBreakBlock
            Vector3 hitPoint = hit.point;
            Vector3 normal = hit.normal;
            Vector3 insidePoint = hitPoint - normal * 0.01f;
            
            Vector3 blockPosition = new Vector3(
                Mathf.FloorToInt(insidePoint.x),
                Mathf.FloorToInt(insidePoint.y),
                Mathf.FloorToInt(insidePoint.z)
            );
            
            lookingAtBlock = terrainGenerator.IsBlockAt(blockPosition);
        }
        
        // Update crosshair color or visibility
        if (crosshair != null)
        {
            Color crosshairColor = lookingAtBlock ? Color.red : Color.white;
            var renderer = crosshair.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material.color = crosshairColor;
            }
        }
    }
    
    // Optional: Add visual/audio feedback methods
    /*
    void PlayBreakEffect(Vector3 position)
    {
        // Add particle effects, block breaking animation, etc.
    }
    
    void PlayBreakSound()
    {
        // Add sound effects
    }
    */
}