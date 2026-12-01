using UnityEngine;
using System.Collections.Generic;
using System.Linq;

// Las hojas son sincronas: el controlador espera las animaciones fuera del arbol.
internal sealed class ReadStrategicOrdersTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    public ReadStrategicOrdersTask(StrategicAIContext context) => this.context = context;

    public override TerminationType Run()
    {
        if (!context.IsActive || context.Global.SharedBlackboard == null)
            return TerminationType.FAILURE;

        context.Objectives.Clear();
        context.Objectives.AddRange(blackboard.GetAllObjectives()
            .OrderByDescending(entry => entry.Value.priority).ThenBy(entry => entry.Key));
        context.Reserved.Clear();
        foreach (var hold in context.Global.ResourceHoldOrders)
        {
            if (hold.assignedUnit != null && hold.assignedUnit.CurrentNode == hold.targetNode &&
                context.Turns.CanUnitAct(hold.assignedUnit))
                context.Reserved.Add(hold.assignedUnit);
        }
        foreach (var entry in context.Objectives)
            Debug.Log($"[IA ESTRATEGICA][ORDEN] {entry.Key} | prioridad {entry.Value.priority}");
        Debug.Log($"[IA ESTRATEGICA] Recolectores reservados: {context.Reserved.Count}");
        return TerminationType.SUCCESS;
    }
}

internal sealed class SelectStrategicActionTask : BehaviourTask
{
    private const float CostEpsilon = 0.001f;
    private readonly StrategicAIContext context;

    public SelectStrategicActionTask(StrategicAIContext context) =>
        this.context = context;

    public override TerminationType Run()
    {
        List<AnimalUnit> units = context.AvailableUnits().ToList();
        context.Global.influenceMap?.Recalculate();

        foreach (var objective in context.Objectives)
        {
            if (context.CompletedObjectives.Contains(objective.Key))
                continue;

            Candidate best = null;
            foreach (AnimalUnit unit in units)
            {
                if (unit.pathfinding == null)
                {
                    Debug.LogWarning(
                        $"[IA ESTRATEGICA] {unit.name}: falta Dijkstra.");
                    continue;
                }

                if (!TryBuildTargets(
                    objective.Key, objective.Value, unit,
                    out List<GridNode> targets,
                    out TacticalPathStyle style,
                    out AnimalUnit targetUnit,
                    out PlayerBase targetBase))
                {
                    continue;
                }

                foreach (GridNode target in targets)
                {
                    List<GridNode> path =
                        unit.pathfinding.FindTacticalPathToAny(
                            unit.CurrentNode, new[] { target }, unit,
                            context.Global.influenceMap, context.PlayerId,
                            style, 1f);
                    if (path == null || path.Count == 0 ||
                        (path.Count == 1 &&
                         targetUnit == null && targetBase == null) ||
                        !TryEstimateTurns(unit, path, out int turns))
                    {
                        continue;
                    }

                    float pathCost = path[path.Count - 1].gCost;
                    if (float.IsNaN(pathCost) || float.IsInfinity(pathCost))
                        continue;

                    Candidate candidate = new Candidate(
                        unit, target, path, targetUnit, targetBase,
                        objective.Key, pathCost, turns);
                    if (IsBetter(candidate, best))
                        best = candidate;
                }
            }

            if (best == null)
            {
                Debug.Log(
                    $"[IA ESTRATEGICA] {objective.Key} (prioridad " +
                    $"{objective.Value.priority}) no tiene ruta válida; " +
                    "se evalúa el siguiente objetivo.");
                continue;
            }

            context.SelectedUnit = best.Unit;
            context.Destination = best.Destination;
            context.TacticalPath = best.Path;
            context.SelectedObjective = best.Objective;
            context.TargetUnit = best.TargetUnit;
            context.TargetBase = best.TargetBase;
            Debug.Log(
                $"[IA ESTRATEGICA][OBJETIVO SELECCIONADO] {best.Objective} " +
                $"(prioridad {objective.Value.priority}) | unidad {best.Unit.name} " +
                $"| destino ({best.Destination.gridX}, {best.Destination.gridZ}) " +
                $"| coste Dijkstra {best.PathCost:0.##} | turnos {best.Turns}");
            return TerminationType.SUCCESS;
        }

        Debug.LogWarning(
            "[IA ESTRATEGICA] No hay un objetivo espacial con ruta viable.");
        return TerminationType.FAILURE;
    }

    private bool TryBuildTargets(
        Blackboard.ObjectiveTypes type,
        Blackboard.ObjectiveData objective,
        AnimalUnit unit,
        out List<GridNode> targets,
        out TacticalPathStyle style,
        out AnimalUnit targetUnit,
        out PlayerBase targetBase)
    {
        targets = new List<GridNode>();
        style = TacticalPathStyle.Neutral;
        targetUnit = null;
        targetBase = null;

        switch (type)
        {
            case Blackboard.ObjectiveTypes.ControlArea:
                style = TacticalPathStyle.Capture;
                AddResourceTargets(unit, targets);
                break;
            case Blackboard.ObjectiveTypes.FocusTile:
                style = TacticalPathStyle.Attack;
                AddTileTargets(
                    objective.targetTile, unit, targets,
                    out targetUnit, out targetBase);
                break;
            case Blackboard.ObjectiveTypes.FocusEnemyUnit:
                style = TacticalPathStyle.Attack;
                targetUnit = objective.targetUnit;
                if (IsEnemyUnit(targetUnit))
                    AddPositionsAround(
                        targetUnit.CurrentNode, unit.attackRange, unit, targets);
                else
                    targetUnit = null;
                break;
            case Blackboard.ObjectiveTypes.IncreaseDefence:
                style = TacticalPathStyle.Defend;
                if (objective.targetTile != null)
                    AddPositionsAround(
                        objective.targetTile, unit.attackRange, unit, targets);
                break;
            case Blackboard.ObjectiveTypes.DefendAllyUnit:
                style = TacticalPathStyle.Defend;
                AnimalUnit protectedUnit = objective.targetUnit;
                if (IsAllyUnit(protectedUnit))
                    AddPositionsAround(
                        protectedUnit.CurrentNode, 1, unit, targets);
                break;
            default:
                return false;
        }

        return targets.Count > 0;
    }

    private void AddResourceTargets(AnimalUnit unit, List<GridNode> targets)
    {
        ResourceZone[] zones =
            Object.FindObjectsByType<ResourceZone>(FindObjectsSortMode.None);
        int enemyId = context.PlayerId == 1 ? 2 : 1;
        GridNode enemyBase = FindBaseNode(enemyId);

        foreach (ResourceZone zone in zones)
        {
            if (zone == null || !zone.isActiveAndEnabled ||
                zone.GetOccupyingPlayer() != 0)
                continue;

            GridNode node = zone.GetNode();
            if (node == null || !node.isWalkable || node.isOccupied ||
                unit.GetTerrainCost(node.terrainType) == int.MaxValue)
                continue;

            float enemyInfluence = 0f;
            context.Global.influenceMap?.TryGetInfluence(
                enemyId, node, out enemyInfluence);
            if (enemyInfluence >
                context.Global.maxEnemyInfluenceOnResource)
                continue;

            int distance = Distance(unit.CurrentNode, node);
            if (distance > context.Global.maxDistanceToResource)
                continue;
            if (enemyBase != null)
            {
                int detour = distance + Distance(node, enemyBase) -
                    Distance(unit.CurrentNode, enemyBase);
                if (detour > context.Global.maxDetourToResource)
                    continue;
            }

            targets.Add(node);
        }

        targets.Sort(CompareNodes);
    }

    private void AddTileTargets(
        GridNode target, AnimalUnit unit, List<GridNode> targets,
        out AnimalUnit targetUnit, out PlayerBase targetBase)
    {
        targetUnit = null;
        targetBase = null;
        if (target == null)
            return;

        if (target.occupant != null)
        {
            targetUnit = target.occupant.GetComponent<AnimalUnit>();
            targetBase = target.occupant.GetComponent<PlayerBase>();
        }

        if (targetUnit != null && IsEnemyUnit(targetUnit))
            AddPositionsAround(
                targetUnit.CurrentNode, unit.attackRange, unit, targets);
        else if (targetUnit != null)
            targetUnit = null;

        if (targetBase != null && targetBase.playerId != context.PlayerId)
            AddPositionsAround(
                targetBase.CurrentNode, unit.attackRange, unit, targets);
        else if (targetBase != null)
            targetBase = null;

        if (targetUnit == null && targetBase == null && target.isWalkable &&
                 (!target.isOccupied || target == unit.CurrentNode))
            targets.Add(target);
    }

    private static void AddPositionsAround(
        GridNode center, int radius, AnimalUnit unit,
        List<GridNode> targets)
    {
        if (center == null || unit.gridManager == null ||
            unit.gridManager.Grid == null)
            return;

        GridNode[,] grid = unit.gridManager.Grid;
        for (int x = 0; x < grid.GetLength(0); x++)
        {
            for (int z = 0; z < grid.GetLength(1); z++)
            {
                GridNode candidate = grid[x, z];
                int distance = Distance(candidate, center);
                if (distance == 0 || distance > radius ||
                    !candidate.isWalkable ||
                    (candidate.isOccupied && candidate != unit.CurrentNode))
                    continue;

                targets.Add(candidate);
            }
        }
        targets.Sort(CompareNodes);
    }

    private static bool TryEstimateTurns(
        AnimalUnit unit, List<GridNode> path, out int turns)
    {
        turns = path.Count == 1 ? 0 : 1;
        float spent = 0f;
        for (int i = 1; i < path.Count; i++)
        {
            float step = unit.GetMovementStepCost(path[i - 1], path[i]);
            if (float.IsNaN(step) || float.IsInfinity(step) ||
                step <= 0f || step > unit.movementPoints)
                return false;

            if (step > unit.movementPoints - spent)
            {
                turns++;
                spent = 0f;
            }
            spent += step;
        }
        return true;
    }

    private bool IsEnemyUnit(AnimalUnit unit)
    {
        if (unit == null || unit.IsDead || unit.CurrentNode == null)
            return false;
        PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
        return owner != null && owner.playerId != context.PlayerId;
    }

    private bool IsAllyUnit(AnimalUnit unit)
    {
        if (unit == null || unit.IsDead || unit.CurrentNode == null)
            return false;
        PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
        return owner != null && owner.playerId == context.PlayerId;
    }

    private GridNode FindBaseNode(int playerId)
    {
        foreach (PlayerBase playerBase in
            Object.FindObjectsByType<PlayerBase>(FindObjectsSortMode.None))
        {
            if (playerBase != null && playerBase.isActiveAndEnabled &&
                !playerBase.IsDestroyed && playerBase.playerId == playerId)
                return playerBase.CurrentNode;
        }
        return null;
    }

    private static int Distance(GridNode a, GridNode b) =>
        Mathf.Max(Mathf.Abs(a.gridX - b.gridX),
                  Mathf.Abs(a.gridZ - b.gridZ));

    private static int CompareNodes(GridNode a, GridNode b)
    {
        if (a == b) return 0;
        if (a == null) return 1;
        if (b == null) return -1;
        int order = a.gridX.CompareTo(b.gridX);
        return order != 0 ? order : a.gridZ.CompareTo(b.gridZ);
    }

    private static bool IsBetter(Candidate candidate, Candidate current)
    {
        if (current == null ||
            candidate.PathCost < current.PathCost - CostEpsilon)
            return true;
        if (Mathf.Abs(candidate.PathCost - current.PathCost) > CostEpsilon)
            return false;
        if (candidate.Turns != current.Turns)
            return candidate.Turns < current.Turns;

        int destinationOrder =
            CompareNodes(candidate.Destination, current.Destination);
        return destinationOrder != 0
            ? destinationOrder < 0
            : CompareNodes(
                candidate.Unit.CurrentNode, current.Unit.CurrentNode) < 0;
    }

    private sealed class Candidate
    {
        public readonly AnimalUnit Unit;
        public readonly GridNode Destination;
        public readonly List<GridNode> Path;
        public readonly AnimalUnit TargetUnit;
        public readonly PlayerBase TargetBase;
        public readonly Blackboard.ObjectiveTypes Objective;
        public readonly float PathCost;
        public readonly int Turns;

        public Candidate(
            AnimalUnit unit, GridNode destination, List<GridNode> path,
            AnimalUnit targetUnit, PlayerBase targetBase,
            Blackboard.ObjectiveTypes objective, float pathCost, int turns)
        {
            Unit = unit;
            Destination = destination;
            Path = path;
            TargetUnit = targetUnit;
            TargetBase = targetBase;
            Objective = objective;
            PathCost = pathCost;
            Turns = turns;
        }
    }
}
