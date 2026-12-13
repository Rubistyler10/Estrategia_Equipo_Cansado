
using UnityEngine;
using System.Collections.Generic;

public enum TacticalPathStyle
{
    Neutral,
    Defend,
    PrepareDefense,
    Capture,
    Attack
}

public class DijkstraPathfinding : MonoBehaviour
{
    public GridManager gridManager;

    [Header("Dijkstra Debug Visualization")]
    public bool showDijkstraGizmos = false;
    public bool showOpenNodes = true;
    public bool showClosedNodes = true;
    public bool showUnwalkableNodes = true;
    public bool showFinalPath = true;
    public bool showAccumulatedCosts = true;
    public bool showTerrainCosts = false;
    public bool showTacticalCosts = false;
    public bool showParentConnections = false;
    public bool showReachableTiles = false;
    public bool showPathComparison = false;
    public bool exclusiveVisualization = true;
    public bool freezeDebugSnapshot = false;

    [Header("Captura de comparacion")]
    public AnimalUnit debugUnit;
    public Transform debugTarget;
    public TacticalPathStyle debugStyle = TacticalPathStyle.Attack;
    [Min(0f)] public float debugInfluenceWeight = 1f;

    public static bool SuppressOtherDebugGizmos { get; private set; }

    private readonly HashSet<GridNode> debugOpenNodes =
        new HashSet<GridNode>();
    private readonly HashSet<GridNode> debugClosedNodes =
        new HashSet<GridNode>();
    private readonly Dictionary<GridNode, float> debugTerrainCosts =
        new Dictionary<GridNode, float>();
    private readonly Dictionary<GridNode, float> debugTacticalCosts =
        new Dictionary<GridNode, float>();

    private GridNode debugStartNode;
    private GridNode debugTargetNode;
    private readonly List<GridNode> debugFinalPath =
        new List<GridNode>();
    private readonly List<GridNode> comparisonNeutralPath =
        new List<GridNode>();
    private readonly List<GridNode> comparisonTacticalPath =
        new List<GridNode>();
    private float debugTotalMovementCost;
    private float debugTotalTacticalCost;
    private float debugTotalSearchCost;
    private float comparisonNeutralMovementCost;
    private float comparisonNeutralSearchCost;
    private float comparisonTacticalMovementCost;
    private float comparisonTacticalSearchCost;
    private bool hasDebugSnapshot;
    private Camera gameCamera;

    private void Awake()
    {
        if (gridManager == null)
            gridManager = FindFirstObjectByType<GridManager>();
        gameCamera = Camera.main;
    }

    private void OnEnable()
    {
        UpdateExclusiveVisualizationState();
    }

    private void OnValidate()
    {
        UpdateExclusiveVisualizationState();
        debugInfluenceWeight = Mathf.Max(0f, debugInfluenceWeight);
    }

    private void OnDisable()
    {
        SuppressOtherDebugGizmos = false;
    }

    private void LateUpdate()
    {
        UpdateExclusiveVisualizationState();
        if (gameCamera == null)
            gameCamera = Camera.main;
    }

    private void UpdateExclusiveVisualizationState()
    {
        SuppressOtherDebugGizmos =
            showDijkstraGizmos && exclusiveVisualization;
    }

    public List<GridNode> FindPath(
    GridNode startNode,
    GridNode targetNode,
    AnimalUnit animal)
    {
        HashSet<GridNode> targets = new HashSet<GridNode>();
        if (targetNode != null)
            targets.Add(targetNode);

        return FindPathInternal(
            startNode, targets, animal, null, 0,
            TacticalPathStyle.Neutral, 0f
        );
    }

    public HashSet<GridNode> FindReachableNodes(
        GridNode startNode,
        AnimalUnit animal,
        float maxCost)
    {
        if (gridManager == null || gridManager.Grid == null ||
            startNode == null || !startNode.isWalkable ||
            float.IsNaN(maxCost) || maxCost < 0f)
        {
            return new HashSet<GridNode>();
        }

        return RunDijkstra(
            startNode,
            new HashSet<GridNode>(),
            animal,
            null,
            0,
            TacticalPathStyle.Neutral,
            0f,
            maxCost,
            out _
        );
    }

    public List<GridNode> FindTacticalPathToAny(
        GridNode startNode,
        IEnumerable<GridNode> targetNodes,
        AnimalUnit animal,
        InfluenceMap influenceMap,
        int playerId,
        TacticalPathStyle style,
        float influenceWeight)
    {
        HashSet<GridNode> targets = new HashSet<GridNode>();
        if (targetNodes != null)
        {
            foreach (GridNode target in targetNodes)
            {
                if (target != null && target.isWalkable &&
                    (!target.isOccupied || target == startNode))
                {
                    targets.Add(target);
                }
            }
        }

        return FindPathInternal(
            startNode, targets, animal, influenceMap, playerId,
            style, Mathf.Max(0f, influenceWeight)
        );
    }

    private List<GridNode> FindPathInternal(
        GridNode startNode,
        HashSet<GridNode> targetNodes,
        AnimalUnit animal,
        InfluenceMap influenceMap,
        int playerId,
        TacticalPathStyle style,
        float influenceWeight)
    {
        if (gridManager == null || gridManager.Grid == null ||
            startNode == null || targetNodes == null ||
            targetNodes.Count == 0 || !startNode.isWalkable)
        {
            return new List<GridNode>();
        }

        RunDijkstra(
            startNode,
            targetNodes,
            animal,
            influenceMap,
            playerId,
            style,
            influenceWeight,
            float.PositiveInfinity,
            out GridNode reachedTarget
        );

        return reachedTarget != null
            ? RetracePath(startNode, reachedTarget)
            : new List<GridNode>();
    }

    private HashSet<GridNode> RunDijkstra(
        GridNode startNode,
        HashSet<GridNode> targetNodes,
        AnimalUnit animal,
        InfluenceMap influenceMap,
        int playerId,
        TacticalPathStyle style,
        float influenceWeight,
        float maxCost,
        out GridNode reachedTarget)
    {
        reachedTarget = null;
        List<GridNode> openList = new List<GridNode>();
        HashSet<GridNode> closedList = new HashSet<GridNode>();
        bool captureDebug = showDijkstraGizmos && !freezeDebugSnapshot;
        if (captureDebug)
        {
            debugOpenNodes.Clear();
            debugClosedNodes.Clear();
            debugTerrainCosts.Clear();
            debugTacticalCosts.Clear();
        }

        // Reiniciamos los datos de búsquedas anteriores.
        foreach (GridNode node in gridManager.Grid)
        {
            node.gCost = float.PositiveInfinity;
            node.parent = null;
        }

        startNode.gCost = 0f;

        openList.Add(startNode);

        while (openList.Count > 0)
        {
            // Dijkstra siempre expande el nodo abierto con menor coste acumulado.
            GridNode currentNode = openList[0];

            foreach (GridNode node in openList)
            {
                if (node.gCost < currentNode.gCost)
                {
                    currentNode = node;
                }
            }

            openList.Remove(currentNode);
            if (currentNode.gCost > maxCost)
                break;

            closedList.Add(currentNode);

            // Hemos llegado al destino.
            if (targetNodes.Contains(currentNode))
            {
                reachedTarget = currentNode;
                break;
            }

            // Exploramos los vecinos.
            foreach (GridNode neighbor in currentNode.neighbors)
            {
                if (IsBlocked(neighbor, startNode) ||
                    closedList.Contains(neighbor))
                {
                    continue;
                }

                if (IsDiagonalMove(currentNode, neighbor) &&
                    HasBlockedCorner(currentNode, neighbor, startNode))
                {
                    continue;
                }

                float stepCost = GetStepCost(
                    currentNode, neighbor, animal
                );
                if (stepCost == float.PositiveInfinity)
                    continue;

                float terrainCost = stepCost;
                float tacticalCost = 0f;
                if (influenceMap != null &&
                    (playerId == 1 || playerId == 2))
                {
                    tacticalCost = GetTacticalCost(
                        neighbor, influenceMap, playerId,
                        style, influenceWeight, terrainCost
                    );
                    stepCost += tacticalCost;
                }

                float newCost = currentNode.gCost + stepCost;
                if (newCost > maxCost)
                    continue;

                if (newCost < neighbor.gCost)
                {
                    neighbor.gCost = newCost;
                    neighbor.parent = currentNode;
                    if (captureDebug)
                    {
                        debugTerrainCosts[neighbor] = terrainCost;
                        debugTacticalCosts[neighbor] = tacticalCost;
                    }

                    if (!openList.Contains(neighbor))
                    {
                        openList.Add(neighbor);
                    }
                }
            }
        }

        if (captureDebug)
        {
            debugOpenNodes.Clear();
            foreach (GridNode openNode in openList)
                debugOpenNodes.Add(openNode);
            debugClosedNodes.Clear();
            foreach (GridNode closedNode in closedList)
                debugClosedNodes.Add(closedNode);

            debugStartNode = startNode;
            debugTargetNode = reachedTarget;
            debugFinalPath.Clear();
            if (reachedTarget != null)
            {
                debugFinalPath.AddRange(
                    RetracePath(startNode, reachedTarget)
                );
            }
            debugTerrainCosts[startNode] = 0f;
            debugTacticalCosts[startNode] = 0f;
            CalculateDebugTotals(animal);
            hasDebugSnapshot = true;
        }

        return closedList;
    }

    private float GetTacticalCost(
        GridNode node,
        InfluenceMap influenceMap,
        int playerId,
        TacticalPathStyle style,
        float influenceWeight,
        float movementCost)
    {
        int enemyId = playerId == 1 ? 2 : 1;
        float threatWeight;
        float supportWeight;
        float objectiveWeight;

        switch (style)
        {
            case TacticalPathStyle.Defend:
                threatWeight = 0.75f;
                supportWeight = 0.8f;
                objectiveWeight = 0.2f;
                break;
            case TacticalPathStyle.PrepareDefense:
                threatWeight = 1.25f;
                supportWeight = 0.6f;
                objectiveWeight = 0.35f;
                break;
            case TacticalPathStyle.Capture:
                threatWeight = 1.5f;
                supportWeight = 0.45f;
                objectiveWeight = 0.1f;
                break;
            case TacticalPathStyle.Attack:
                threatWeight = 1.1f;
                supportWeight = 0.7f;
                objectiveWeight = 0.25f;
                break;
            default:
                return 0f;
        }

        influenceMap.TryGetInfluence(
            enemyId, InfluenceLayer.Threat, node, out float threat);
        influenceMap.TryGetInfluence(
            playerId, InfluenceLayer.Support, node, out float support);

        float cost = Mathf.Max(
            0f, threat * threatWeight - support * supportWeight
        ) * influenceWeight;

        InfluenceLayer objectiveLayer =
            style == TacticalPathStyle.Defend ||
            style == TacticalPathStyle.PrepareDefense
                ? InfluenceLayer.OwnBaseObjective
                : InfluenceLayer.EnemyBaseObjective;
        influenceMap.TryGetInfluence(
            playerId, objectiveLayer, node, out float objectiveValue);
        if (style == TacticalPathStyle.Capture)
        {
            influenceMap.TryGetInfluence(
                playerId, InfluenceLayer.ResourceValue, node,
                out float resourceValue);
            objectiveValue = Mathf.Max(objectiveValue, resourceValue);
        }

        float objectiveDiscount = Mathf.Min(
            movementCost * 0.5f,
            Mathf.Max(0f, objectiveValue) * objectiveWeight
        );
        return Mathf.Max(0f, cost - objectiveDiscount);
    }

    private void CalculateDebugTotals(AnimalUnit animal)
    {
        debugTotalMovementCost = 0f;
        debugTotalTacticalCost = 0f;
        debugTotalSearchCost = debugTargetNode != null
            ? debugTargetNode.gCost
            : 0f;

        for (int i = 1; i < debugFinalPath.Count; i++)
        {
            GridNode from = debugFinalPath[i - 1];
            GridNode to = debugFinalPath[i];
            float movementCost =
                animal != null
                    ? animal.GetMovementStepCost(from, to)
                    : gridManager.GetMovementCost(from, to);
            debugTotalMovementCost += movementCost;

            if (debugTacticalCosts.TryGetValue(to, out float tacticalCost))
                debugTotalTacticalCost += tacticalCost;
        }
    }

    [ContextMenu("Capturar comparacion de rutas")]
    public void CapturePathComparison()
    {
        if (gridManager == null || gridManager.Grid == null ||
            debugUnit == null || debugUnit.CurrentNode == null ||
            debugTarget == null)
        {
            Debug.LogWarning(
                "Dijkstra Debug: asigna Unidad de depuracion y Objetivo de depuracion."
            );
            return;
        }

        GridNode target =
            gridManager.GetNodeFromWorldPosition(debugTarget.position);
        if (target == null || !target.isWalkable)
        {
            Debug.LogWarning(
                "Dijkstra Debug: el objetivo no esta sobre una casilla transitable."
            );
            return;
        }

        comparisonNeutralPath.Clear();
        comparisonTacticalPath.Clear();

        List<GridNode> neutral =
            FindPath(debugUnit.CurrentNode, target, debugUnit);
        comparisonNeutralPath.AddRange(neutral);
        comparisonNeutralMovementCost =
            CalculateMovementPathCost(comparisonNeutralPath, debugUnit);
        comparisonNeutralSearchCost =
            comparisonNeutralPath.Count > 0
                ? comparisonNeutralPath[comparisonNeutralPath.Count - 1].gCost
                : 0f;

        PlayerOwnership owner =
            debugUnit.GetComponent<PlayerOwnership>();
        InfluenceMap influenceMap =
            FindFirstObjectByType<InfluenceMap>();
        int playerId = owner != null ? owner.playerId : 0;
        if (influenceMap == null)
            playerId = 0;

        List<GridNode> tactical =
            playerId == 1 || playerId == 2
                ? FindTacticalPathToAny(
                    debugUnit.CurrentNode,
                    new[] { target },
                    debugUnit,
                    influenceMap,
                    playerId,
                    debugStyle,
                    debugInfluenceWeight
                )
                : new List<GridNode>();
        comparisonTacticalPath.AddRange(tactical);
        comparisonTacticalMovementCost =
            CalculateMovementPathCost(comparisonTacticalPath, debugUnit);
        comparisonTacticalSearchCost =
            CalculateTacticalSearchCost(comparisonTacticalPath);

        hasDebugSnapshot = hasDebugSnapshot ||
            comparisonNeutralPath.Count > 0 ||
            comparisonTacticalPath.Count > 0;
        showPathComparison = true;
        UpdateExclusiveVisualizationState();
        Debug.Log(
            "[DIJKSTRA DEBUG] Ruta neutral: " +
            comparisonNeutralMovementCost.ToString("0.00") +
            " coste de movimiento. Ruta tactica: " +
            comparisonTacticalMovementCost.ToString("0.00") +
            " coste de movimiento."
        );
    }

    private float CalculateMovementPathCost(
        List<GridNode> path, AnimalUnit animal)
    {
        float cost = 0f;
        if (path == null || animal == null)
            return cost;

        for (int i = 1; i < path.Count; i++)
        {
            cost += animal.GetMovementStepCost(path[i - 1], path[i]);
        }
        return cost;
    }

    private float CalculateTacticalSearchCost(List<GridNode> path)
    {
        if (path == null || path.Count == 0)
            return 0f;

        float movementCost = 0f;
        float tacticalCost = 0f;
        for (int i = 1; i < path.Count; i++)
        {
            GridNode from = path[i - 1];
            GridNode to = path[i];
            movementCost += debugUnit != null
                ? debugUnit.GetMovementStepCost(from, to)
                : 0f;
        }

        if (debugTargetNode != null)
            tacticalCost = Mathf.Max(
                0f, debugTargetNode.gCost - movementCost
            );
        return movementCost + tacticalCost;
    }

    private void OnDrawGizmos()
    {
        if (!showDijkstraGizmos || gridManager == null ||
            gridManager.Grid == null ||
            InfluenceMap.SuppressOtherDebugGizmos)
        {
            return;
        }

        GridNode[,] grid = gridManager.Grid;
        float cubeSize = gridManager.cellSize * 0.82f;
        Vector3 cubeHeight = Vector3.up * 0.14f;

        if (showUnwalkableNodes)
        {
            Gizmos.color = new Color(1f, 0f, 0f, 0.75f);
            foreach (GridNode node in grid)
            {
                if (node != null && !node.isWalkable)
                    Gizmos.DrawCube(
                        node.worldPosition + cubeHeight,
                        new Vector3(cubeSize, 0.03f, cubeSize)
                    );
            }
        }

        if (showOpenNodes)
        {
            Gizmos.color = new Color(1f, 0.85f, 0f, 0.8f);
            foreach (GridNode node in debugOpenNodes)
            {
                if (node != null)
                    Gizmos.DrawCube(
                        node.worldPosition + cubeHeight,
                        new Vector3(cubeSize, 0.04f, cubeSize)
                    );
            }
        }

        if (showClosedNodes)
        {
            Gizmos.color = new Color(1f, 0.45f, 0f, 0.78f);
            foreach (GridNode node in debugClosedNodes)
            {
                if (node != null)
                    Gizmos.DrawCube(
                        node.worldPosition + cubeHeight,
                        new Vector3(cubeSize, 0.04f, cubeSize)
                    );
            }
        }

        if (showReachableTiles)
        {
            Gizmos.color = new Color(0f, 1f, 0.25f, 0.5f);
            foreach (GridNode node in debugClosedNodes)
            {
                if (node != null && node.isWalkable)
                    Gizmos.DrawCube(
                        node.worldPosition + Vector3.up * 0.18f,
                        new Vector3(cubeSize, 0.05f, cubeSize)
                    );
            }
        }

        if (debugStartNode != null)
        {
            Gizmos.color = Color.blue;
            Gizmos.DrawCube(
                debugStartNode.worldPosition + Vector3.up * 0.22f,
                new Vector3(cubeSize, 0.06f, cubeSize)
            );
        }

        if (debugTargetNode != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawCube(
                debugTargetNode.worldPosition + Vector3.up * 0.22f,
                new Vector3(cubeSize, 0.06f, cubeSize)
            );
        }

        if (showParentConnections)
        {
            Gizmos.color = new Color(0.35f, 0.35f, 1f, 0.9f);
            foreach (GridNode node in debugClosedNodes)
            {
                if (node != null && node.parent != null)
                    Gizmos.DrawLine(
                        node.parent.worldPosition + Vector3.up * 0.16f,
                        node.worldPosition + Vector3.up * 0.16f
                    );
            }
        }

        if (showFinalPath && debugFinalPath.Count > 1)
        {
            Gizmos.color = Color.cyan;
            for (int i = 1; i < debugFinalPath.Count; i++)
            {
                Gizmos.DrawLine(
                    debugFinalPath[i - 1].worldPosition +
                        Vector3.up * 0.25f,
                    debugFinalPath[i].worldPosition +
                        Vector3.up * 0.25f
                );
                Gizmos.DrawSphere(
                    debugFinalPath[i].worldPosition +
                        Vector3.up * 0.25f,
                    gridManager.cellSize * 0.09f
                );
            }
        }

        if (showPathComparison)
        {
            DrawComparisonRoute(
                comparisonNeutralPath,
                new Color(1f, 0f, 1f, 1f)
            );
            DrawComparisonRoute(
                comparisonTacticalPath,
                new Color(0f, 1f, 1f, 1f)
            );
        }
    }

    private void DrawComparisonRoute(
        List<GridNode> path, Color routeColor)
    {
        if (path == null || path.Count < 2)
            return;

        Gizmos.color = routeColor;
        for (int i = 1; i < path.Count; i++)
        {
            Gizmos.DrawLine(
                path[i - 1].worldPosition + Vector3.up * 0.28f,
                path[i].worldPosition + Vector3.up * 0.28f
            );
            Gizmos.DrawSphere(
                path[i].worldPosition + Vector3.up * 0.28f,
                gridManager.cellSize * 0.07f
            );
        }
    }

    private void OnGUI()
    {
        if (!showDijkstraGizmos || !Application.isPlaying ||
            gameCamera == null || gridManager == null ||
            gridManager.Grid == null)
        {
            return;
        }

        float boxWidth = showAccumulatedCosts ? 210f : 150f;
        GUI.Box(
            new Rect(10f, 10f, boxWidth, 58f),
            "Dijkstra Debug\n" +
            "g = coste total | MP = movimiento | tactico = influencia"
        );

        if (showPathComparison)
        {
            GUI.Box(
                new Rect(10f, 74f, 280f, 50f),
                "Ruta neutral MP: " +
                    comparisonNeutralMovementCost.ToString("0.00") +
                    "  B: " + comparisonNeutralSearchCost.ToString("0.00") +
                    "\nRuta tactica MP: " +
                    comparisonTacticalMovementCost.ToString("0.00") +
                    "  B: " + comparisonTacticalSearchCost.ToString("0.00")
            );
        }

        foreach (GridNode node in gridManager.Grid)
        {
            if (node == null)
                continue;

            bool inOpen = debugOpenNodes.Contains(node);
            bool inClosed = debugClosedNodes.Contains(node);
            if (!showAccumulatedCosts && !showTerrainCosts &&
                !showTacticalCosts && !showReachableTiles)
            {
                continue;
            }

            if (!inOpen && !inClosed)
                continue;

            Vector3 screen = gameCamera.WorldToScreenPoint(
                node.worldPosition + Vector3.up * 0.35f
            );
            if (screen.z <= 0f)
                continue;

            float x = Mathf.Clamp(screen.x - 55f, 0f, Screen.width - 110f);
            float y = Mathf.Clamp(
                Screen.height - screen.y - 12f,
                0f, Screen.height - 42f
            );

            string label = "";
            if (showAccumulatedCosts)
            {
                float gCost = node.gCost;
                label += "g=" +
                    (float.IsPositiveInfinity(gCost)
                        ? "-"
                        : gCost.ToString("0.00"));
            }
            if (showTerrainCosts &&
                debugTerrainCosts.TryGetValue(node, out float terrainCost))
            {
                if (label.Length > 0) label += "\n";
                label += "MP=" + terrainCost.ToString("0.00");
            }
            if (showTacticalCosts &&
                debugTacticalCosts.TryGetValue(node, out float tacticalCost))
            {
                if (label.Length > 0) label += "\n";
                label += "T=" + tacticalCost.ToString("0.00");
            }
            if (showReachableTiles && debugClosedNodes.Contains(node))
            {
                if (label.Length > 0) label += "\n";
                label += "alcanzable";
            }

            if (label.Length > 0)
                GUI.Label(new Rect(x, y, 110f, 42f), label);
        }

        if (hasDebugSnapshot)
        {
            string routeInfo =
                "Ruta final MP=" + debugTotalMovementCost.ToString("0.00") +
                " | tactico=" + debugTotalTacticalCost.ToString("0.00");
            if (!float.IsNaN(debugTotalSearchCost) &&
                !float.IsInfinity(debugTotalSearchCost))
                routeInfo += " | g=" +
                    debugTotalSearchCost.ToString("0.00");
            GUI.Box(
                new Rect(Screen.width - 330f, 10f, 320f, 34f),
                routeInfo
            );
        }
    }

    private bool IsBlocked(GridNode node, GridNode startNode)
    {
        return !node.isWalkable ||
               (node.isOccupied && node != startNode);
    }

    private bool IsDiagonalMove(GridNode from, GridNode to)
    {
        return from.gridX != to.gridX &&
               from.gridZ != to.gridZ;
    }

    private bool HasBlockedCorner(
        GridNode from, GridNode to, GridNode startNode)
    {
        GridNode horizontal =
            gridManager.Grid[to.gridX, from.gridZ];
        GridNode vertical =
            gridManager.Grid[from.gridX, to.gridZ];

        return IsBlocked(horizontal, startNode) &&
               IsBlocked(vertical, startNode);
    }

    private float GetStepCost(
        GridNode from, GridNode destination, AnimalUnit animal)
    {
        if (animal == null)
            return gridManager.GetMovementCost(from, destination);

        return animal.GetMovementStepCost(from, destination);
    }

    private List<GridNode> RetracePath(
        GridNode startNode, GridNode targetNode)
    {
        List<GridNode> path = new List<GridNode>();

        GridNode currentNode = targetNode;

        while (currentNode != startNode)
        {
            path.Add(currentNode);
            currentNode = currentNode.parent;
        }

        path.Add(startNode);
        path.Reverse();

        return path;
    }
}
