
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

                if (influenceMap != null &&
                    (playerId == 1 || playerId == 2))
                {
                    stepCost += GetTacticalCost(
                        neighbor, influenceMap, playerId,
                        style, influenceWeight, stepCost
                    );
                }

                float newCost = currentNode.gCost + stepCost;
                if (newCost > maxCost)
                    continue;

                if (newCost < neighbor.gCost)
                {
                    neighbor.gCost = newCost;
                    neighbor.parent = currentNode;

                    if (!openList.Contains(neighbor))
                    {
                        openList.Add(neighbor);
                    }
                }
            }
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
