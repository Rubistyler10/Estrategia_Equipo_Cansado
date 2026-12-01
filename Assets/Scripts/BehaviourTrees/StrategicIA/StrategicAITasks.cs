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
        // Aggression orders modify the tactical risk penalty, not movement legality.
        int aggression = context.Objectives.Where(e => e.Key == Blackboard.ObjectiveTypes.IncreaseAggression).Select(e => e.Value.priority).DefaultIfEmpty(0).Max();
        int caution = context.Objectives.Where(e => e.Key == Blackboard.ObjectiveTypes.DecreaseAggression).Select(e => e.Value.priority).DefaultIfEmpty(0).Max();
        context.AttackRiskWeight = Mathf.Clamp(1f + (caution - aggression) / 200f, 0.5f, 2f);
        foreach (var hold in context.Global.ResourceHoldOrders)
        {
            if (hold.assignedUnit != null && hold.assignedUnit.CurrentNode == hold.targetNode &&
                context.Turns.CanUnitAct(hold.assignedUnit))
                {
                context.Reserved.Add(hold.assignedUnit);
                Debug.Log($"[IA ESTRATEGICA][MANTENER] {hold.assignedUnit.name} en ({hold.targetNode.gridX}, {hold.targetNode.gridZ})");
            }
        }
        foreach (var entry in context.Objectives)
            Debug.Log($"[IA ESTRATEGICA][ORDEN] {entry.Key} | prioridad {entry.Value.priority}");
        Debug.Log($"[IA ESTRATEGICA] Recolectores reservados: {context.Reserved.Count}");
        return TerminationType.SUCCESS;
    }
}

internal sealed class SelectResourceCollectorTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    public SelectResourceCollectorTask(StrategicAIContext context) => this.context = context;

    public override TerminationType Run()
    {
        var objective = context.Objectives.FirstOrDefault(e => e.Key == Blackboard.ObjectiveTypes.ControlArea);
        if (!context.Objectives.Any(e => e.Key == Blackboard.ObjectiveTypes.ControlArea))
        {
            Debug.LogWarning("[IA ESTRATEGICA][DIAGNOSTICO] No existe ControlArea en Blackboard.");
            return TerminationType.FAILURE;
        }
        GridNode target = objective.Value.targetTile;
        if (target == null || !target.isWalkable || target.isOccupied)
        {
            Debug.LogWarning("[IA ESTRATEGICA][DIAGNOSTICO] Destino nulo, bloqueado u ocupado.");
            return TerminationType.FAILURE;
        }
        Debug.Log($"[IA ESTRATEGICA][DIAGNOSTICO] Destino ControlArea: ({target.gridX}, {target.gridZ})");

        int bestTurns = int.MaxValue;
        float bestMovementCost = float.PositiveInfinity;
        var available = context.AvailableUnits().Where(u => u.CanMove()).ToList();
        Debug.Log($"[IA ESTRATEGICA][DIAGNOSTICO] Unidades disponibles: {available.Count}");
        context.Global.influenceMap?.Recalculate();
        foreach (AnimalUnit unit in available)
        {
            if (unit.pathfinding == null)
            {
                Debug.LogWarning(
                    $"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: Dijkstra nulo");
                continue;
            }

            Debug.Log(
                $"[IA ESTRATEGICA][DIJKSTRA INICIO] {unit.name} desde " +
                $"({unit.CurrentNode.gridX}, {unit.CurrentNode.gridZ}) hasta " +
                $"({target.gridX}, {target.gridZ}) | MP {unit.movementPoints}");
            List<GridNode> path =
                unit.pathfinding.FindTacticalPathToAny(
                    unit.CurrentNode,
                    new[] { target },
                    unit,
                    context.Global.influenceMap,
                    context.PlayerId,
                    TacticalPathStyle.Capture,
                    1f
                );
            Debug.Log(
                $"[IA ESTRATEGICA][DIJKSTRA FIN] Nodos de ruta: " +
                $"{(path == null ? -1 : path.Count)}");
            if (path == null || path.Count < 2)
            {
                Debug.LogWarning(
                    $"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: sin ruta Dijkstra");
                continue;
            }

            int turns = 1;
            float spent = 0f;
            float movementCost = 0f;
            bool valid = true;
            for (int i = 1; i < path.Count; i++)
            {
                float step = unit.GetMovementStepCost(path[i - 1], path[i]);
                if (float.IsPositiveInfinity(step) ||
                    step > unit.movementPoints)
                {
                    Debug.LogWarning(
                        $"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: paso " +
                        $"intransitable en ({path[i].gridX}, {path[i].gridZ})");
                    valid = false;
                    break;
                }

                if (step > unit.movementPoints - spent)
                {
                    turns++;
                    spent = 0f;
                }
                spent += step;
                movementCost += step;
            }
            if (!valid) continue;
            if (turns < bestTurns ||
                (turns == bestTurns && movementCost < bestMovementCost))
            {
                bestTurns = turns;
                bestMovementCost = movementCost;
                context.SelectedUnit = unit;
                context.SelectedObjective = Blackboard.ObjectiveTypes.ControlArea;
                context.Destination = target;
                context.TacticalPath = path;
            }
        }
        if (context.SelectedUnit == null)
        {
            Debug.LogWarning("[IA ESTRATEGICA][DIAGNOSTICO] Ninguna unidad seleccionada tras evaluar rutas.");
            return TerminationType.FAILURE;
        }
        Debug.Log(
            $"[IA ESTRATEGICA][CAPTURA] {context.SelectedUnit.name} -> " +
            $"({target.gridX}, {target.gridZ}) | coste movimiento " +
            $"{bestMovementCost} | turnos estimados {bestTurns}");
        return TerminationType.SUCCESS;
    }
}

internal sealed class NoStrategicActionTask : BehaviourTask
{
    public override TerminationType Run()
    {
        Debug.Log("[IA ESTRATEGICA] No quedan objetivos viables sin procesar.");
        return TerminationType.SUCCESS;
    }
}

// A synchronous leaf for each concrete combat/defence objective.
internal sealed class SelectCombatObjectiveTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    private readonly Blackboard.ObjectiveTypes type;
    private readonly Blackboard.ObjectiveData data;
    public SelectCombatObjectiveTask(StrategicAIContext context,
        Blackboard.ObjectiveTypes type, Blackboard.ObjectiveData data)
    { this.context = context; this.type = type; this.data = data; }

    internal static int Distance(GridNode a, GridNode b) =>
        Mathf.Max(Mathf.Abs(a.gridX - b.gridX), Mathf.Abs(a.gridZ - b.gridZ));

    public override TerminationType Run()
    {
        GridNode target = data.targetTile;
        AnimalUnit enemy = null;
        PlayerBase enemyBase = null;
        bool defence = type == Blackboard.ObjectiveTypes.IncreaseDefence ||
            type == Blackboard.ObjectiveTypes.DefendAllyUnit;
        var enemies = Object.FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None)
            .Where(u => u.isActiveAndEnabled && !u.IsDead && u.CurrentHealth > 0 &&
                u.CurrentNode != null && u.TryGetComponent<PlayerOwnership>(out var owner) &&
                owner.playerId != context.PlayerId).ToList();
        if (type == Blackboard.ObjectiveTypes.FocusEnemyUnit)
        {
            enemy = data.targetUnit;
            if (enemy == null || !enemies.Contains(enemy)) return TerminationType.FAILURE;
            target = enemy.CurrentNode;
        }
        else if (defence)
        {
            if (type == Blackboard.ObjectiveTypes.DefendAllyUnit)
            {
                var ally = data.targetUnit;
                if (ally == null || ally.IsDead || !context.Turns.CanUnitAct(ally))
                    return TerminationType.FAILURE;
                target = ally.CurrentNode;
            }
            if (target == null) return TerminationType.FAILURE;
            int radius = type == Blackboard.ObjectiveTypes.DefendAllyUnit ? 3 : Mathf.Max(1, data.targetAreaRadius);
            enemy = enemies.Where(u => Distance(u.CurrentNode, target) <= radius)
                .OrderBy(u => Distance(u.CurrentNode, target))
                .ThenBy(u => u.CurrentNode.gridX).ThenBy(u => u.CurrentNode.gridZ).FirstOrDefault();
            if (enemy != null) target = enemy.CurrentNode;
        }
        else if (type == Blackboard.ObjectiveTypes.FocusTile)
        {
            enemyBase = Object.FindObjectsByType<PlayerBase>(FindObjectsSortMode.None)
                .FirstOrDefault(b => b.playerId != context.PlayerId && !b.IsDestroyed && b.CurrentNode == target);
            if (enemyBase == null) return TerminationType.FAILURE;
        }
        if (target == null || context.Global.gridManager == null) return TerminationType.FAILURE;
        var style = defence || type == Blackboard.ObjectiveTypes.FocusEnemyUnit
            ? (context.Global.LastDecision == GlobalAIController.StrategicDecision.PrepareDefense
                ? TacticalPathStyle.PrepareDefense : TacticalPathStyle.Defend)
            : TacticalPathStyle.Attack;
        context.Global.influenceMap?.Recalculate();
        float bestCost = float.PositiveInfinity;
        int bestTurns = int.MaxValue;
        foreach (var unit in context.AvailableUnits())
        {
            bool attacks = enemy != null || enemyBase != null;
            if (attacks && !unit.CanAttack()) continue;
            int range = attacks ? unit.attackRange : 1;
            bool alreadyThere = Distance(unit.CurrentNode, target) <= range && unit.CurrentNode != target;
            List<GridNode> path;
            if (alreadyThere) path = new List<GridNode> { unit.CurrentNode };
            else
            {
                if (!unit.CanMove() || unit.pathfinding == null) continue;
                var destinations = new List<GridNode>();
                for (int x = target.gridX - range; x <= target.gridX + range; x++)
                for (int z = target.gridZ - range; z <= target.gridZ + range; z++)
                {
                    var node = context.Global.gridManager.GetNode(x, z);
                    if (node != null && node != target && node.isWalkable && !node.isOccupied)
                        destinations.Add(node);
                }
                path = unit.pathfinding.FindTacticalPathToAny(unit.CurrentNode, destinations,
                    unit, context.Global.influenceMap, context.PlayerId, style, style == TacticalPathStyle.Attack ? context.AttackRiskWeight : 1f);
            }
            if (path == null || path.Count == 0) continue;
            int turns = path.Count == 1 ? 0 : 1;
            float cost = 0f, spent = 0f;
            bool valid = true;
            for (int i = 1; i < path.Count; i++)
            {
                float step = unit.GetMovementStepCost(path[i-1], path[i]);
                if (float.IsPositiveInfinity(step) || step > unit.movementPoints) { valid = false; break; }
                if (spent + step > unit.movementPoints) { turns++; spent = 0f; }
                spent += step; cost += step;
            }
            if (!valid || turns > bestTurns || (turns == bestTurns && cost >= bestCost)) continue;
            bestTurns = turns; bestCost = cost;
            context.SelectedUnit = unit;
            context.SelectedObjective = type;
            context.Destination = path[path.Count-1];
            context.TacticalPath = path;
            context.EnemyTarget = enemy;
            context.BaseTarget = enemyBase;
        }
        if (context.SelectedUnit == null) return TerminationType.FAILURE;
        Debug.Log($"[IA ESTRATEGICA][{type}] {context.SelectedUnit.name} -> ({context.Destination.gridX}, {context.Destination.gridZ}) | turnos {bestTurns}");
        return TerminationType.SUCCESS;
    }
}

// Decorator: record the first attempt only when the selector actually visits the branch.
internal sealed class AttemptStrategicObjectiveTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    private readonly Blackboard.ObjectiveTypes type;
    public AttemptStrategicObjectiveTask(StrategicAIContext context,
        Blackboard.ObjectiveTypes type, BehaviourTask task)
    {
        this.context = context;
        this.type = type;
        children = new[] { task };
    }
    public override TerminationType Run()
    {
        if (!context.Attempted.Add(type)) return TerminationType.FAILURE;
        var result = children[0].Run();
        if (result == TerminationType.FAILURE)
            Debug.Log($"[IA ESTRATEGICA][OMITIR] {type}: sin accion viable.");
        return result;
    }
}

// Dynamic selector: Blackboard priorities determine the order of its children.
internal sealed class SelectNextStrategicActionTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    public SelectNextStrategicActionTask(StrategicAIContext context) => this.context = context;

    private BehaviourTask BuildBranch(KeyValuePair<Blackboard.ObjectiveTypes, Blackboard.ObjectiveData> entry, bool combatOnly)
    {
        switch (entry.Key)
        {
            case Blackboard.ObjectiveTypes.ControlArea:
                return combatOnly ? null : new SelectResourceCollectorTask(context);
            case Blackboard.ObjectiveTypes.ExpandInfluence:
                return combatOnly ? null : new RecruitStrategicUnitTask(context);
            case Blackboard.ObjectiveTypes.FocusTile:
            case Blackboard.ObjectiveTypes.FocusEnemyUnit:
            case Blackboard.ObjectiveTypes.IncreaseDefence:
            case Blackboard.ObjectiveTypes.DefendAllyUnit:
                return new SelectCombatObjectiveTask(context, entry.Key, entry.Value);
            default:
                return null; // aggression modifiers are applied in ReadStrategicOrdersTask
        }
    }

    public override TerminationType Run()
    {
        context.ClearSelection();
        var branches = new List<BehaviourTask>();
        foreach (var entry in context.Objectives)
        {
            if (context.Attempted.Contains(entry.Key)) continue;
            var task = BuildBranch(entry, false);
            if (task != null)
                branches.Add(new AttemptStrategicObjectiveTask(context, entry.Key, task));
        }
        // After the first pass, allocate remaining troops to combat orders.
        // Each successful combat branch consumes one previously unassigned unit.
        foreach (var entry in context.Objectives)
        {
            var task = BuildBranch(entry, true);
            if (task != null) branches.Add(task);
        }
        if (branches.Count == 0) return TerminationType.FAILURE;
        var selector = new Selector(branches.ToArray());
        selector.BindBlackboard(blackboard);
        return selector.Run();
    }
}

// Recruitment uses the real spawner, which validates cost, spawn cell and turn quota.
internal sealed class RecruitStrategicUnitTask : BehaviourTask
{
    private readonly StrategicAIContext context;
    public RecruitStrategicUnitTask(StrategicAIContext context) => this.context = context;
    public override TerminationType Run()
    {
        if (!context.IsActive || !context.Global.NeedsReinforcements || context.Recruited)
            return TerminationType.FAILURE;
        var spawner = context.Turns.unitSpawner;
        var resources = context.Turns.resourceManager;
        if (spawner == null || resources == null) return TerminationType.FAILURE;
        int food = resources.GetFood(context.PlayerId);
        var candidates = new[] {
            (type: AnimalType.Jabali, prefab: spawner.jabaliPrefab, cost: spawner.costeJabali),
            (type: AnimalType.Tigre, prefab: spawner.tigrePrefab, cost: spawner.costeTigre),
            (type: AnimalType.Gorila, prefab: spawner.gorilaPrefab, cost: spawner.costeGorila),
            (type: AnimalType.Cocodrilo, prefab: spawner.cocodriloPrefab, cost: spawner.costeCocodrilo),
            (type: AnimalType.Camello, prefab: spawner.camelloPrefab, cost: spawner.costeCamello)
        };
        bool defence = context.Global.LastDecision == GlobalAIController.StrategicDecision.Defend ||
            context.Global.LastDecision == GlobalAIController.StrategicDecision.PrepareDefense;
        bool capture = context.Global.LastDecision == GlobalAIController.StrategicDecision.Capture;
        var ranked = candidates.Where(c => c.prefab != null && c.cost >= 0 && c.cost <= food && c.prefab.GetComponent<AnimalUnit>() != null)
            .Select(c => new { c.type, c.cost, unit = c.prefab.GetComponent<AnimalUnit>() })
            .OrderByDescending(c => defence ? (c.unit.defense * 2f + c.unit.attack + c.unit.maxHealth * 0.2f) / Mathf.Max(1, c.cost) :
                capture ? (c.unit.movementPoints / (float)Mathf.Max(1, c.unit.plainMovementCost) + c.unit.attack * 0.25f) / Mathf.Max(1, c.cost) :
                (c.unit.attack * 2f + c.unit.movementPoints + c.unit.maxHealth * 0.1f) / Mathf.Max(1, c.cost))
            .ThenBy(c => c.cost).ThenBy(c => c.type);
        foreach (var candidate in ranked)
        {
            if (!spawner.CreateUnit(context.PlayerId, candidate.type)) continue;
            context.Recruited = true;
            Debug.Log($"[IA ESTRATEGICA][RECLUTAR] {candidate.type} | coste {candidate.cost}");
            return TerminationType.SUCCESS;
        }
        Debug.Log($"[IA ESTRATEGICA][RECLUTAR] Sin compra viable | alimentos {food}");
        return TerminationType.FAILURE;
    }
}
