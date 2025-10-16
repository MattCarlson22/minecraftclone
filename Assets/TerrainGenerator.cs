using System;
using System.Collections.Generic;
using UnityEngine;

public class TerrainGenerator : MonoBehaviour
{
    [Header("Block Prefabs")]
    public GameObject dirtPrefab;
    public GameObject stonePrefab;
    public GameObject bedrockPrefab;
    public GameObject grassBlockPrefab;

    [Header("Terrain Settings")]
    public int chunkSize = 32;
    public float noiseScale = 0.1f;
    public int terrainHeight = 10;
    public int renderDistance = 10; // 20x20 chunk box (10 chunks in each direction)
    
    [Header("Advanced Terrain Settings")]
    public float mountainNoiseScale = 0.02f; // Larger scale for mountain placement
    public float mountainThreshold = 0.7f; // How rare mountains are (0-1)
    public int mountainHeight = 25; // Additional height for mountains
    public float smoothingScale = 0.03f; // For overall terrain smoothing (smaller = smoother)
    public float detailNoiseScale = 0.15f; // For small terrain details (reduced for smoother terrain)
    public int minTerrainHeight = 3; // Minimum terrain height to prevent holes
    
    [Header("Performance Settings")]
    public int maxChunksPerFrame = 1; // Limit chunks generated per frame
    public bool useCoroutines = true; // Use coroutines for smoother generation
    public bool useObjectPooling = false; // Enable object pooling for better performance
    public int poolSize = 1000; // Number of objects to pre-instantiate
    
    [Header("Rendering Optimizations")]
    public bool useMeshCombining = true; // Combine meshes to reduce draw calls
    public bool useFrustumCulling = true; // Only render visible chunks
    public bool useStaticBatching = true; // Enable static batching for blocks
    public int lodDistance = 100; // Distance for level of detail switching
    public bool enableOcclusion = true; // Enable occlusion culling
    
    [Header("Player Reference")]
    public Transform player; // Assign the player transform in the inspector
    
    private Dictionary<Vector2Int, GameObject> chunks = new Dictionary<Vector2Int, GameObject>();
    private Vector2Int lastPlayerChunk = Vector2Int.zero;
    private Queue<Vector2Int> chunksToGenerate = new Queue<Vector2Int>();
    private bool isGeneratingChunk = false;
    private Vector2Int spawnChunk; // Store the initial spawn chunk for prioritization
    
    // Performance optimization caches
    private Dictionary<Vector2Int, int> heightCache = new Dictionary<Vector2Int, int>();
    private Queue<GameObject> blockPool = new Queue<GameObject>();
    
    // Rendering optimization variables
    private Camera playerCamera;
    private Dictionary<Vector2Int, MeshRenderer[]> chunkRenderers = new Dictionary<Vector2Int, MeshRenderer[]>();
    
    // Block breaking system for mesh combining
    private Dictionary<Vector2Int, Dictionary<Vector3, GameObject>> chunkBlockData = new Dictionary<Vector2Int, Dictionary<Vector3, GameObject>>();
    private Dictionary<Vector2Int, HashSet<Vector3>> brokenBlocks = new Dictionary<Vector2Int, HashSet<Vector3>>();

    [Header("Forest Settings")]
    public bool enableTrees = true;
    [Range(0.0f, 1.0f)] public float treeThreshold = 0.78f; // Higher = fewer trees
    public float treeNoiseScale = 0.035f; // Spatial distribution
    public int minTreeHeight = 4;
    public int maxTreeHeight = 6;
    public int canopyRadius = 2;
    public GameObject logPrefab;     // Assign a log/wood block
    public GameObject leavesPrefab;  // Assign a leaves block (prefer non-opaque or foliage material)
    [Range(0f, 1f)] public float twoByTwoTrunkChance = 0.25f; // Probability to create 2x2 trunks

    // Ensure all dictionary/set keys use canonical integer coordinates (avoid -0.0 vs 0.0 issues)
    private static Vector3 Canonical(Vector3 pos)
    {
        return new Vector3(
            Mathf.RoundToInt(pos.x),
            Mathf.RoundToInt(pos.y),
            Mathf.RoundToInt(pos.z)
        );
    }

    public void Start()
    {
        // If no player assigned, try to find one
        if (player == null)
        {
            GameObject playerObj = GameObject.FindWithTag("Player");
            if (playerObj != null)
                player = playerObj.transform;
            else
                player = Camera.main.transform; // Fallback to main camera
        }
        
        // Get camera reference for frustum culling
        playerCamera = Camera.main;
        if (playerCamera == null && player != null)
        {
            playerCamera = player.GetComponent<Camera>();
        }
        
        // Initialize object pooling if enabled
        if (useObjectPooling)
        {
            InitializeObjectPool();
        }
        
        // Store the spawn chunk for prioritization
        spawnChunk = GetChunkCoordinate(player.position);
        
        // Generate initial terrain around starting position
        UpdateTerrain();
    }

    void Update()
    {
        if (player == null) return;
        
        Vector2Int currentPlayerChunk = GetChunkCoordinate(player.position);
        
        // Only update terrain if player moved to a different chunk
        if (currentPlayerChunk != lastPlayerChunk)
        {
            UpdateTerrain();
            lastPlayerChunk = currentPlayerChunk;
        }
        
        // Process chunk generation queue
        if (!useCoroutines)
        {
            ProcessChunkGeneration();
        }
        
        // Update rendering optimizations
        if (useFrustumCulling && playerCamera != null)
        {
            UpdateFrustumCulling();
        }
    }

    Vector2Int GetChunkCoordinate(Vector3 worldPosition)
    {
        int chunkX = Mathf.FloorToInt(worldPosition.x / chunkSize);
        int chunkZ = Mathf.FloorToInt(worldPosition.z / chunkSize);
        return new Vector2Int(chunkX, chunkZ);
    }

    bool IsChunkInQueue(Vector2Int chunkCoord)
    {
        return chunksToGenerate.Contains(chunkCoord);
    }

    void UpdateTerrain()
    {
        if (player == null) return;
        
        Vector2Int playerChunk = GetChunkCoordinate(player.position);
        
        // Create list of chunks to generate with priority ordering
        List<Vector2Int> newChunks = new List<Vector2Int>();
        
        // Collect all chunks within the 20x20 box
        for (int x = playerChunk.x - renderDistance; x <= playerChunk.x + renderDistance; x++)
        {
            for (int z = playerChunk.y - renderDistance; z <= playerChunk.y + renderDistance; z++)
            {
                Vector2Int chunkCoord = new Vector2Int(x, z);
                
                if (!chunks.ContainsKey(chunkCoord) && !IsChunkInQueue(chunkCoord))
                {
                    newChunks.Add(chunkCoord);
                }
            }
        }
        
        // Sort chunks by priority (chunks below spawn point first, then by distance to player)
        newChunks.Sort((a, b) => {
            // First priority: chunks below spawn point (negative Z relative to spawn)
            bool aIsBelowSpawn = a.y < spawnChunk.y;
            bool bIsBelowSpawn = b.y < spawnChunk.y;
            
            if (aIsBelowSpawn && !bIsBelowSpawn) return -1;
            if (!aIsBelowSpawn && bIsBelowSpawn) return 1;
            
            // Second priority: distance to player
            float distA = Vector2Int.Distance(a, playerChunk);
            float distB = Vector2Int.Distance(b, playerChunk);
            return distA.CompareTo(distB);
        });
        
        // Add prioritized chunks to generation queue
        foreach (var chunkCoord in newChunks)
        {
            chunksToGenerate.Enqueue(chunkCoord);
        }
        
        // Start chunk generation process
        if (useCoroutines && !isGeneratingChunk && chunksToGenerate.Count > 0)
        {
            StartCoroutine(GenerateChunksCoroutine());
        }
        
        // Remove chunks that are outside the 20x20 box
        List<Vector2Int> chunksToRemove = new List<Vector2Int>();
        foreach (var chunk in chunks)
        {
            Vector2Int chunkCoord = chunk.Key;
            
            // Check if chunk is outside the 20x20 box
            if (Mathf.Abs(chunkCoord.x - playerChunk.x) > renderDistance ||
                Mathf.Abs(chunkCoord.y - playerChunk.y) > renderDistance)
            {
                chunksToRemove.Add(chunkCoord);
            }
        }
        
        // Actually remove the chunks outside the box
        foreach (var chunkCoord in chunksToRemove)
        {
            if (chunks.ContainsKey(chunkCoord))
            {
                // Clear height cache for removed chunks
                ClearHeightCacheForChunk(chunkCoord);
                
                // Clear renderer cache
                chunkRenderers.Remove(chunkCoord);
                
                // Clear block data for chunk
                chunkBlockData.Remove(chunkCoord);
                brokenBlocks.Remove(chunkCoord);
                
                if (useObjectPooling)
                {
                    ReturnChunkToPool(chunks[chunkCoord]);
                }
                else
                {
                    DestroyImmediate(chunks[chunkCoord]);
                }
                chunks.Remove(chunkCoord);
            }
        }
    }

    void GenerateChunk(Vector2Int chunkCoord)
    {
        GameObject chunkParent = new GameObject($"Chunk_{chunkCoord.x}_{chunkCoord.y}");
        chunkParent.transform.parent = transform;
        
        Vector3 chunkWorldPosition = new Vector3(chunkCoord.x * chunkSize, 0, chunkCoord.y * chunkSize);
        
        // Pre-calculate heights for smoother generation
        int[,] heights = new int[chunkSize, chunkSize];
        for (int x = 0; x < chunkSize; x++)
        {
            for (int z = 0; z < chunkSize; z++)
            {
                float worldX = chunkWorldPosition.x + x;
                float worldZ = chunkWorldPosition.z + z;
                heights[x, z] = CalculateTerrainHeight(worldX, worldZ);
            }
        }
        
        // Smooth the heights to reduce holes and jagged edges
        heights = SmoothHeights(heights);
        
        // Lists to store blocks by type for mesh combining
        List<GameObject> blockInstances = new List<GameObject>();
        Dictionary<GameObject, List<Vector3>> blocksByType = new Dictionary<GameObject, List<Vector3>>();
        
        // Initialize block data for this chunk
        if (useMeshCombining)
        {
            chunkBlockData[chunkCoord] = new Dictionary<Vector3, GameObject>();
            brokenBlocks[chunkCoord] = new HashSet<Vector3>();
        }
        
        // Track occupied positions in this chunk for local conflict checks (works for both modes)
        HashSet<Vector3> occupiedPositions = new HashSet<Vector3>();

        // Generate blocks based on smoothed heights
        for (int x = 0; x < chunkSize; x++)
        {
            for (int z = 0; z < chunkSize; z++)
            {
                float worldX = chunkWorldPosition.x + x;
                float worldZ = chunkWorldPosition.z + z;
                int height = heights[x, z];
                
                for (int y = 0; y <= height; y++)
                {
                    GameObject blockPrefab = GetBlockPrefab(y, height);
                    Vector3 blockPosition = Canonical(new Vector3(worldX, y, worldZ));
                    
                    if (useMeshCombining)
                    {
                        // Store positions for mesh combining
                        if (!blocksByType.ContainsKey(blockPrefab))
                        {
                            blocksByType[blockPrefab] = new List<Vector3>();
                        }
                        blocksByType[blockPrefab].Add(blockPosition);
                        
                        // Store block data for individual breaking
                        chunkBlockData[chunkCoord][blockPosition] = blockPrefab;
                        occupiedPositions.Add(blockPosition);
                    }
                    else
                    {
                        GameObject blockInstance = CreateBlockInstance(blockPrefab, blockPosition, chunkParent.transform);
                        if (blockInstance != null)
                        {
                            blockInstances.Add(blockInstance);
                            occupiedPositions.Add(blockPosition);
                        }
                    }
                }
            }
        }

        // Tree generation pass
        if (enableTrees)
        {
            GenerateTreesInChunk(chunkCoord, chunkWorldPosition, heights, chunkParent, blocksByType, blockInstances, occupiedPositions);
        }
        
        if (useMeshCombining)
        {
            // Create combined meshes for each block type
            CreateCombinedMeshes(blocksByType, chunkParent, chunkCoord);
        }
        else
        {
            // Apply static batching if enabled
            if (useStaticBatching && blockInstances.Count > 0)
            {
                StaticBatchingUtility.Combine(chunkParent);
            }
            
            // Store renderers for frustum culling
            MeshRenderer[] renderers = chunkParent.GetComponentsInChildren<MeshRenderer>();
            chunkRenderers[chunkCoord] = renderers;
        }
        
        chunks[chunkCoord] = chunkParent;
    }

    void GenerateTreesInChunk(
        Vector2Int chunkCoord,
        Vector3 chunkWorldPosition,
        int[,] heights,
        GameObject chunkParent,
        Dictionary<GameObject, List<Vector3>> blocksByType,
        List<GameObject> blockInstances,
        HashSet<Vector3> occupied)
    {
        // Fallback prefabs if not assigned and prevent leaves==logs
        GameObject logPf = logPrefab != null ? logPrefab : (grassBlockPrefab != null ? grassBlockPrefab : stonePrefab);
        GameObject leavesPf = leavesPrefab != null ? leavesPrefab : grassBlockPrefab;
        if (leavesPf == null || leavesPf == logPf)
        {
            leavesPf = grassBlockPrefab != null && grassBlockPrefab != logPf ? grassBlockPrefab : stonePrefab;
        }

        // Use smaller effective sizes to avoid oversized trees if inspector values are large
        int effCanopyRadius = Mathf.Clamp(canopyRadius, 0, 2);
        int effMinH = Mathf.Clamp(minTreeHeight, 3, 5);
        int effMaxH = Mathf.Clamp(maxTreeHeight, effMinH, 6);
        // Keep trees fully within chunk to avoid cross-chunk writes
    int trunkMaxSize = 2;
    int margin = effCanopyRadius + trunkMaxSize; // room for 2x2 trunks and canopy
        int start = Mathf.Max(1, margin);
        int end = Mathf.Max(start + 1, chunkSize - margin);
        // If the chunk is very small, ensure we still have a workable interior
        if (end - start < 2)
        {
            start = Mathf.Clamp(1, 0, chunkSize - 2);
            end = Mathf.Clamp(chunkSize - 1, 2, chunkSize - 1);
        }

        System.Random prng = new System.Random(
            (chunkCoord.x * 73856093) ^ (chunkCoord.y * 19349663)
        );

        for (int x = start; x < end; x++)
        {
            for (int z = start; z < end; z++)
            {
                float worldX = chunkWorldPosition.x + x;
                float worldZ = chunkWorldPosition.z + z;

                // Sparse distribution using noise
                float n = Mathf.PerlinNoise(worldX * treeNoiseScale, worldZ * treeNoiseScale);
                if (n < treeThreshold) continue;

                int groundY = heights[x, z];
                // Only grow trees on grass tops
                Vector3 groundPos = Canonical(new Vector3(worldX, groundY, worldZ));
                if (!occupied.Contains(groundPos)) continue;
                if (useMeshCombining)
                {
                    if (!chunkBlockData[chunkCoord].TryGetValue(groundPos, out var pf) || pf != grassBlockPrefab)
                        continue;
                }
                // Randomize tree height slightly but deterministically
                int treeH = prng.Next(effMinH, effMaxH + 1);

                // Choose trunk footprint size: 1x1 or 2x2
                int trunkSize = (prng.NextDouble() < twoByTwoTrunkChance) ? 2 : 1;

                // Build trunk upward (square footprint trunkSize x trunkSize)
                for (int ty = 1; ty <= treeH; ty++)
                {
                    for (int tx = 0; tx < trunkSize; tx++)
                    {
                        for (int tz = 0; tz < trunkSize; tz++)
                        {
                            Vector3 trunkPos = Canonical(new Vector3(worldX + tx, groundY + ty, worldZ + tz));
                            if (occupied.Contains(trunkPos)) continue; // avoid overwriting anything
                            PlaceBlockInChunk(trunkPos, logPf, chunkCoord, chunkParent, blocksByType, blockInstances, occupied);
                        }
                    }
                }

                // Leaves canopy centered near top
                int canopyY = groundY + treeH;
                int canopyCenterX = (int)worldX + (trunkSize == 2 ? 1 : 0); // approximate center over 2x2
                int canopyCenterZ = (int)worldZ + (trunkSize == 2 ? 1 : 0);
                for (int dx = -effCanopyRadius; dx <= effCanopyRadius; dx++)
                {
                    for (int dy = -effCanopyRadius; dy <= effCanopyRadius; dy++)
                    {
                        for (int dz = -effCanopyRadius; dz <= effCanopyRadius; dz++)
                        {
                            // Simple spherical-ish canopy
                            float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                            if (dist > effCanopyRadius + 0.2f) continue;

                            int lx = canopyCenterX + dx;
                            int ly = canopyY + dy;
                            int lz = canopyCenterZ + dz;
                            if (ly <= 0) continue;
                            Vector3 leafPos = Canonical(new Vector3(lx, ly, lz));

                            // Don't replace trunk center at the top
                            if (dx == 0 && dz == 0 && dy == 0) continue;
                            if (occupied.Contains(leafPos)) continue;
                            PlaceBlockInChunk(leafPos, leavesPf, chunkCoord, chunkParent, blocksByType, blockInstances, occupied);
                        }
                    }
                }
            }
        }
    }

    void PlaceBlockInChunk(
        Vector3 blockPosition,
        GameObject prefab,
        Vector2Int chunkCoord,
        GameObject chunkParent,
        Dictionary<GameObject, List<Vector3>> blocksByType,
        List<GameObject> blockInstances,
        HashSet<Vector3> occupied)
    {
        // Ensure this position is within this chunk horizontally
        Vector2Int posChunk = GetChunkCoordinate(blockPosition);
        if (posChunk != chunkCoord) return; // keep trees fully within chunk

        if (useMeshCombining)
        {
            if (!blocksByType.ContainsKey(prefab))
                blocksByType[prefab] = new List<Vector3>();
            blocksByType[prefab].Add(blockPosition);
            chunkBlockData[chunkCoord][blockPosition] = prefab;
        }
        else
        {
            GameObject blockInstance = CreateBlockInstance(prefab, blockPosition, chunkParent.transform);
            if (blockInstance != null)
                blockInstances.Add(blockInstance);
        }
        occupied.Add(blockPosition);
    }

    int[,] SmoothHeights(int[,] heights)
    {
        int[,] smoothed = new int[chunkSize, chunkSize];
        
        for (int x = 0; x < chunkSize; x++)
        {
            for (int z = 0; z < chunkSize; z++)
            {
                int sum = 0;
                int count = 0;
                
                // Average with neighboring heights for smoothing
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nx = x + dx;
                        int nz = z + dz;
                        
                        if (nx >= 0 && nx < chunkSize && nz >= 0 && nz < chunkSize)
                        {
                            sum += heights[nx, nz];
                            count++;
                        }
                    }
                }
                
                smoothed[x, z] = sum / count;
            }
        }
        
        return smoothed;
    }

    GameObject GetBlockPrefab(int y, int height)
    {
        if (y == 0)
        {
            return bedrockPrefab;
        }
        else if (y < height - 3)
        {
            return stonePrefab;
        }
        else if (y == height) // Top layer - use grass block
        {
            return grassBlockPrefab;
        }
        else
        {
            return dirtPrefab;
        }
    }

    int CalculateTerrainHeight(float worldX, float worldZ)
    {
        // Check cache first for performance
        Vector2Int gridPos = new Vector2Int(Mathf.FloorToInt(worldX), Mathf.FloorToInt(worldZ));
        if (heightCache.ContainsKey(gridPos))
        {
            return heightCache[gridPos];
        }
        
        // Base terrain using smoother noise
        float baseNoise = Mathf.PerlinNoise(worldX * smoothingScale, worldZ * smoothingScale);
        int baseHeight = Mathf.FloorToInt(baseNoise * terrainHeight);
        
        // Add smaller details with reduced intensity
        float detailNoise = Mathf.PerlinNoise(worldX * detailNoiseScale, worldZ * detailNoiseScale);
        int detailHeight = Mathf.FloorToInt(detailNoise * 2); // Reduced from 3 to 2
        
        // Mountain generation
        float mountainNoise = Mathf.PerlinNoise(worldX * mountainNoiseScale, worldZ * mountainNoiseScale);
        int mountainAddition = 0;
        
        if (mountainNoise > mountainThreshold)
        {
            // Create mountain peak with falloff
            float mountainIntensity = (mountainNoise - mountainThreshold) / (1f - mountainThreshold);
            mountainIntensity = Mathf.Pow(mountainIntensity, 1.5f); // Reduced power for smoother peaks
            mountainAddition = Mathf.FloorToInt(mountainIntensity * mountainHeight);
        }
        
        // Original noise with reduced influence for compatibility
        float originalNoise = Mathf.PerlinNoise(worldX * noiseScale, worldZ * noiseScale);
        int originalHeight = Mathf.FloorToInt(originalNoise * terrainHeight * 0.2f); // Further reduced influence
        
        // Combine all height influences
        int finalHeight = baseHeight + detailHeight + mountainAddition + originalHeight;
        
        // Ensure minimum height to prevent holes
        finalHeight = Mathf.Max(minTerrainHeight, finalHeight);
        
        // Cache the result for performance
        heightCache[gridPos] = finalHeight;
        
        return finalHeight;
    }

    void InitializeObjectPool()
    {
        // Create a pool of block objects for better performance
        GameObject[] prefabs = { dirtPrefab, stonePrefab, bedrockPrefab, grassBlockPrefab };
        
        for (int i = 0; i < poolSize; i++)
        {
            GameObject prefab = prefabs[i % prefabs.Length];
            GameObject pooledObject = Instantiate(prefab);
            pooledObject.SetActive(false);
            blockPool.Enqueue(pooledObject);
        }
    }

    GameObject GetPooledBlock()
    {
        if (blockPool.Count > 0)
        {
            return blockPool.Dequeue();
        }
        return null;
    }

    void ReturnChunkToPool(GameObject chunk)
    {
        // Return all child blocks to the pool
        foreach (Transform child in chunk.transform)
        {
            child.gameObject.SetActive(false);
            blockPool.Enqueue(child.gameObject);
        }
        DestroyImmediate(chunk);
    }

    void ClearHeightCacheForChunk(Vector2Int chunkCoord)
    {
        // Remove cached heights for this chunk to save memory
        Vector3 chunkWorldPosition = new Vector3(chunkCoord.x * chunkSize, 0, chunkCoord.y * chunkSize);
        
        for (int x = 0; x < chunkSize; x++)
        {
            for (int z = 0; z < chunkSize; z++)
            {
                Vector2Int gridPos = new Vector2Int(
                    Mathf.FloorToInt(chunkWorldPosition.x + x),
                    Mathf.FloorToInt(chunkWorldPosition.z + z)
                );
                heightCache.Remove(gridPos);
            }
        }
    }

    GameObject CreateBlockInstance(GameObject prefab, Vector3 position, Transform parent)
    {
        GameObject blockInstance;
        if (useObjectPooling)
        {
            blockInstance = GetPooledBlock();
            if (blockInstance != null)
            {
                blockInstance.transform.position = position;
                blockInstance.transform.rotation = Quaternion.identity;
                blockInstance.transform.parent = parent;
                blockInstance.SetActive(true);
            }
        }
        else
        {
            blockInstance = Instantiate(prefab, position, Quaternion.identity, parent);
        }
        return blockInstance;
    }

    void CreateCombinedMeshes(Dictionary<GameObject, List<Vector3>> blocksByType, GameObject chunkParent, Vector2Int chunkCoord)
    {
        List<MeshRenderer> renderers = new List<MeshRenderer>();
        
        foreach (var kvp in blocksByType)
        {
            GameObject prefab = kvp.Key;
            List<Vector3> positions = kvp.Value;
            
            if (positions.Count == 0) continue;
            
            // Get mesh and material from prefab
            MeshFilter prefabMeshFilter = prefab.GetComponent<MeshFilter>();
            MeshRenderer prefabRenderer = prefab.GetComponent<MeshRenderer>();
            
            if (prefabMeshFilter == null || prefabRenderer == null) continue;
            
            // Ensure we have a valid mesh
            if (prefabMeshFilter.sharedMesh == null)
            {
                Debug.LogWarning($"Prefab {prefab.name} has no mesh! Skipping mesh combining for this type.");
                continue;
            }
            
            // Create combined mesh object
            GameObject combinedObject = new GameObject($"Combined_{prefab.name}");
            combinedObject.transform.parent = chunkParent.transform;
            
            MeshFilter meshFilter = combinedObject.AddComponent<MeshFilter>();
            MeshRenderer meshRenderer = combinedObject.AddComponent<MeshRenderer>();
            
            // Copy materials properly
            if (prefabRenderer.sharedMaterials != null && prefabRenderer.sharedMaterials.Length > 0)
            {
                // Copy all materials from the prefab
                Material[] materials = new Material[prefabRenderer.sharedMaterials.Length];
                for (int i = 0; i < prefabRenderer.sharedMaterials.Length; i++)
                {
                    materials[i] = prefabRenderer.sharedMaterials[i];
                }
                meshRenderer.sharedMaterials = materials;
            }
            else if (prefabRenderer.sharedMaterial != null)
            {
                // Fallback to single material
                meshRenderer.sharedMaterial = prefabRenderer.sharedMaterial;
            }
            else
            {
                Debug.LogWarning($"Prefab {prefab.name} has no material! Using default material.");
                // Create a basic material as fallback
                Material defaultMat = new Material(Shader.Find("Standard"));
                meshRenderer.sharedMaterial = defaultMat;
            }
            
            // Create combined mesh
            CombineInstance[] combineInstances = new CombineInstance[positions.Count];
            for (int i = 0; i < positions.Count; i++)
            {
                combineInstances[i].mesh = prefabMeshFilter.sharedMesh;
                combineInstances[i].transform = Matrix4x4.TRS(positions[i] - chunkParent.transform.position, Quaternion.identity, Vector3.one);
            }
            
            Mesh combinedMesh = new Mesh();
            combinedMesh.name = $"CombinedMesh_{prefab.name}_{chunkCoord.x}_{chunkCoord.y}";
            combinedMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; // Support large meshes
            combinedMesh.CombineMeshes(combineInstances, true, true); // Merge submeshes and apply transforms
            combinedMesh.RecalculateNormals();
            combinedMesh.RecalculateBounds();
            
            meshFilter.mesh = combinedMesh;
            
            // Add collision detection for block breaking
            if (useMeshCombining)
            {
                // Add a mesh collider for block breaking detection
                MeshCollider blockCollider = combinedObject.AddComponent<MeshCollider>();
                blockCollider.sharedMesh = combinedMesh;
                blockCollider.convex = false;
                
                // Note: BlockBreakingHandler removed - using Interaction.cs instead
            }
            
            // Add occlusion culling if enabled
            if (enableOcclusion && !useMeshCombining) // Don't double-add colliders
            {
                MeshCollider collider = combinedObject.AddComponent<MeshCollider>();
                collider.sharedMesh = combinedMesh;
                collider.convex = false;
            }
            
            renderers.Add(meshRenderer);
        }
        
        // Store renderers for frustum culling
        chunkRenderers[chunkCoord] = renderers.ToArray();
    }

    void UpdateFrustumCulling()
    {
        if (playerCamera == null) return;
        
        Plane[] frustumPlanes = GeometryUtility.CalculateFrustumPlanes(playerCamera);
        
        foreach (var kvp in chunkRenderers)
        {
            Vector2Int chunkCoord = kvp.Key;
            MeshRenderer[] renderers = kvp.Value;
            
            // Calculate chunk bounds
            Vector3 chunkCenter = new Vector3(chunkCoord.x * chunkSize + chunkSize * 0.5f, terrainHeight * 0.5f, chunkCoord.y * chunkSize + chunkSize * 0.5f);
            Bounds chunkBounds = new Bounds(chunkCenter, new Vector3(chunkSize, terrainHeight + mountainHeight, chunkSize));
            
            bool isVisible = GeometryUtility.TestPlanesAABB(frustumPlanes, chunkBounds);
            
            // Enable/disable renderers based on visibility
            foreach (var renderer in renderers)
            {
                if (renderer != null)
                {
                    renderer.enabled = isVisible;
                }
            }
        }
    }

    // Enhanced public method for block breaking with raycast support
    public bool BreakBlockAtRaycast(RaycastHit hit)
    {
        if (hit.collider == null) return false;
        
        // Calculate the block position from the hit point and normal
        Vector3 hitPoint = hit.point;
        Vector3 normal = hit.normal;
        
        // Move the hit point slightly away from the surface to ensure we're inside the block
        Vector3 insidePoint = hitPoint - normal * 0.01f;
        
        // Calculate exact block coordinates using FloorToInt for consistency
        Vector3 blockPosition = Canonical(new Vector3(
            Mathf.FloorToInt(insidePoint.x),
            Mathf.FloorToInt(insidePoint.y),
            Mathf.FloorToInt(insidePoint.z)
        ));
        
        Debug.Log($"TerrainGenerator: Breaking block at {blockPosition} from hit point {hitPoint}");
        
        return BreakBlock(blockPosition);
    }

    // Public methods for block breaking system
    public bool BreakBlock(Vector3 worldPosition)
    {
        Vector2Int chunkCoord = GetChunkCoordinate(worldPosition);
        Vector3 blockPosition = Canonical(new Vector3(
            Mathf.Floor(worldPosition.x),
            Mathf.Floor(worldPosition.y),
            Mathf.Floor(worldPosition.z)
        ));
        
        if (!chunks.ContainsKey(chunkCoord)) return false;
        
        if (useMeshCombining)
        {
            return BreakBlockInCombinedChunk(chunkCoord, blockPosition);
        }
        else
        {
            return BreakBlockInNormalChunk(chunkCoord, blockPosition);
        }
    }

    bool BreakBlockInCombinedChunk(Vector2Int chunkCoord, Vector3 blockPosition)
    {
        Debug.Log($"Attempting to break block in combined chunk {chunkCoord} at position {blockPosition}");
        
        // Check if chunk exists
        if (!chunkBlockData.ContainsKey(chunkCoord))
        {
            Debug.Log($"Chunk {chunkCoord} not found in chunkBlockData");
            return false;
        }
        
        // Check if block exists at this position
        if (!chunkBlockData[chunkCoord].ContainsKey(blockPosition))
        {
            Debug.Log($"Block at {blockPosition} not found in chunk {chunkCoord}");
            Debug.Log($"Available blocks in chunk: {string.Join(", ", chunkBlockData[chunkCoord].Keys)}");
            return false;
        }
        
        // Check if block is already broken
        if (brokenBlocks[chunkCoord].Contains(blockPosition))
        {
            Debug.Log($"Block at {blockPosition} is already broken");
            return false;
        }
        
        Debug.Log($"Successfully breaking block at {blockPosition} in chunk {chunkCoord}");
        
        // Mark block as broken
        brokenBlocks[chunkCoord].Add(blockPosition);
        
        // Regenerate the chunk with broken blocks excluded
        RegenerateChunkMesh(chunkCoord);
        
        return true;
    }

    bool BreakBlockInNormalChunk(Vector2Int chunkCoord, Vector3 blockPosition)
    {
        GameObject chunk = chunks[chunkCoord];
        
        // Find and destroy the specific block
        foreach (Transform child in chunk.transform)
        {
            if (Vector3.Distance(child.position, blockPosition) < 0.1f)
            {
                if (useObjectPooling)
                {
                    child.gameObject.SetActive(false);
                    blockPool.Enqueue(child.gameObject);
                }
                else
                {
                    DestroyImmediate(child.gameObject);
                }
                return true;
            }
        }
        
        return false;
    }

    void RegenerateChunkMesh(Vector2Int chunkCoord)
    {
        if (!chunks.ContainsKey(chunkCoord) || !chunkBlockData.ContainsKey(chunkCoord))
            return;

        GameObject chunkParent = chunks[chunkCoord];

        // Clear existing combined meshes immediately so visuals update this frame
        foreach (Transform child in chunkParent.transform)
        {
            if (child.name.StartsWith("Combined_"))
            {
                DestroyImmediate(child.gameObject);
            }
        }

        // Rebuild block type dictionary excluding broken blocks
        Dictionary<GameObject, List<Vector3>> blocksByType = new Dictionary<GameObject, List<Vector3>>();
        foreach (var blockData in chunkBlockData[chunkCoord])
        {
            Vector3 position = blockData.Key;
            GameObject prefab = blockData.Value;
            if (brokenBlocks[chunkCoord].Contains(position))
                continue;
            if (!blocksByType.ContainsKey(prefab))
                blocksByType[prefab] = new List<Vector3>();
            blocksByType[prefab].Add(position);
        }

        // Recreate combined meshes immediately
        CreateCombinedMeshes(blocksByType, chunkParent, chunkCoord);
        
        // Ensure physics picks up new colliders
        Physics.SyncTransforms();
    }

    public bool IsBlockAt(Vector3 worldPosition)
    {
        Vector2Int chunkCoord = GetChunkCoordinate(worldPosition);
        Vector3 blockPosition = Canonical(new Vector3(
            Mathf.Floor(worldPosition.x),
            Mathf.Floor(worldPosition.y),
            Mathf.Floor(worldPosition.z)
        ));
        
        if (!chunks.ContainsKey(chunkCoord)) return false;
        
        if (useMeshCombining) 
        {
            return chunkBlockData.ContainsKey(chunkCoord) &&
                   chunkBlockData[chunkCoord].ContainsKey(blockPosition) &&
                   !brokenBlocks[chunkCoord].Contains(blockPosition);
        }
        else
        {
            GameObject chunk = chunks[chunkCoord];
            foreach (Transform child in chunk.transform)
            {
                if (Vector3.Distance(child.position, blockPosition) < 0.1f && child.gameObject.activeInHierarchy)
                {
                    return true;
                }
            }
        }
        
        return false;
    }

    // Place a block aligned to the voxel grid at worldPosition using the provided prefab
    public bool PlaceBlock(Vector3 worldPosition, GameObject prefab)
    {
        Vector2Int chunkCoord = GetChunkCoordinate(worldPosition);
        Vector3 blockPosition = new Vector3(
            Mathf.Floor(worldPosition.x),
            Mathf.Floor(worldPosition.y),
            Mathf.Floor(worldPosition.z)
        );

        if (!chunks.ContainsKey(chunkCoord) || prefab == null)
            return false;

        // Don't place if already occupied
        if (IsBlockAt(blockPosition))
            return false;

        if (useMeshCombining)
        {
            // Ensure dictionaries are present
            if (!chunkBlockData.ContainsKey(chunkCoord))
                chunkBlockData[chunkCoord] = new Dictionary<Vector3, GameObject>();
            if (!brokenBlocks.ContainsKey(chunkCoord))
                brokenBlocks[chunkCoord] = new HashSet<Vector3>();

            // Remove from broken set if previously broken
            brokenBlocks[chunkCoord].Remove(blockPosition);

            // Add block data and regenerate combined mesh
            chunkBlockData[chunkCoord][blockPosition] = prefab;
            RegenerateChunkMesh(chunkCoord);
            return true;
        }
        else
        {
            // Instantiate a single block in normal chunk mode
            GameObject chunkParent = chunks[chunkCoord];
            CreateBlockInstance(prefab, blockPosition, chunkParent.transform);
            return true;
        }
    }

    System.Collections.IEnumerator GenerateChunksCoroutine()
    {
        isGeneratingChunk = true;
        
        while (chunksToGenerate.Count > 0)
        {
            int chunksThisFrame = 0;
            
            while (chunksThisFrame < maxChunksPerFrame && chunksToGenerate.Count > 0)
            {
                Vector2Int chunkCoord = chunksToGenerate.Dequeue();
                
                if (!chunks.ContainsKey(chunkCoord))
                {
                    GenerateChunk(chunkCoord);
                    chunksThisFrame++;
                }
            }
            
            // Wait for next frame
            yield return null;
        }
        
        isGeneratingChunk = false;
    }

    void ProcessChunkGeneration()
    {
        int chunksThisFrame = 0;
        
        while (chunksThisFrame < maxChunksPerFrame && chunksToGenerate.Count > 0)
        {
            Vector2Int chunkCoord = chunksToGenerate.Dequeue();
            
            if (!chunks.ContainsKey(chunkCoord))
            {
                GenerateChunk(chunkCoord);
                chunksThisFrame++;
            }
        }
    }
}

// Component to handle block breaking on combined meshes
public class BlockBreakingHandler : MonoBehaviour
{
    private TerrainGenerator terrainGenerator;
    private Vector2Int chunkCoord;
    private GameObject blockType;
    
    public void Initialize(TerrainGenerator generator, Vector2Int chunk, GameObject type)
    {
        terrainGenerator = generator;
        chunkCoord = chunk;
        blockType = type;
    }
}
