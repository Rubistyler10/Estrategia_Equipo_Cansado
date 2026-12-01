using UnityEngine;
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

        // Fase 1: no sacrificar una defensa de mayor prioridad por un recurso.
        if (context.Objectives.Any(e => e.Value.priority > objective.Value.priority &&
            (e.Key == Blackboard.ObjectiveTypes.IncreaseDefence || e.Key == Blackboard.ObjectiveTypes.FocusEnemyUnit)))
        {
            Debug.Log("[IA ESTRATEGICA] Captura aplazada: defensa prioritaria (pendiente de implementar).");
            return TerminationType.FAILURE;
        }

        int bestTurns = int.MaxValue;
        long bestCost = long.MaxValue;
        var available = context.AvailableUnits().ToList();
        Debug.Log($"[IA ESTRATEGICA][DIAGNOSTICO] Unidades disponibles: {available.Count}");
        foreach (AnimalUnit unit in available)
        {
            if (unit.pathfinding == null) { Debug.LogWarning($"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: pathfinding nulo"); continue; }
            Debug.Log($"[IA ESTRATEGICA][A* INICIO] {unit.name} desde ({unit.CurrentNode.gridX}, {unit.CurrentNode.gridZ}) hasta ({target.gridX}, {target.gridZ}) | MP {unit.movementPoints}");
            Debug.Log($"[IA ESTRATEGICA][COSTES] Llanura {unit.GetTerrainCost(TerrainType.Plain)} | Desierto {unit.GetTerrainCost(TerrainType.Desert)} | Nieve {unit.GetTerrainCost(TerrainType.Snow)} | Agua {unit.GetTerrainCost(TerrainType.Water)}");
            System.Collections.Generic.List<GridNode> path;
            try
            {
                path = unit.pathfinding.FindPath(unit.CurrentNode, target, unit);
            }
            catch (System.Exception exception)
            {
                Debug.LogError("[IA ESTRATEGICA][A* ERROR] " + exception);
                throw;
            }
            Debug.Log($"[IA ESTRATEGICA][A* FIN] Nodos de ruta: {(path == null ? -1 : path.Count)}");
            if (path == null || path.Count < 2) { Debug.LogWarning($"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: sin ruta A*"); continue; }
            long cost = 0;
            int turns = 1, spent = 0;
            bool valid = true;
            for (int i = 1; i < path.Count; i++)
            {
                int step = unit.GetTerrainCost(path[i].terrainType);
                if (step <= 0 || step > unit.movementPoints) { Debug.LogWarning($"[IA ESTRATEGICA][DIAGNOSTICO] {unit.name}: terreno {path[i].terrainType}, coste {step}, MP {unit.movementPoints}, casilla ({path[i].gridX}, {path[i].gridZ})"); valid = false; break; }
                if (step > unit.movementPoints - spent) { turns++; spent = 0; }
                spent += step;
                cost += step;
            }
            if (!valid) continue;
            if (turns < bestTurns || (turns == bestTurns && cost < bestCost))
            {
                bestTurns = turns;
                bestCost = cost;
                context.SelectedUnit = unit;
                context.Destination = target;
            }
        }
        if (context.SelectedUnit == null)
        {
            Debug.LogWarning("[IA ESTRATEGICA][DIAGNOSTICO] Ninguna unidad seleccionada tras evaluar rutas.");
            return TerminationType.FAILURE;
        }
        Debug.Log($"[IA ESTRATEGICA][CAPTURA] {context.SelectedUnit.name} -> ({target.gridX}, {target.gridZ}) | coste {bestCost} | turnos estimados {bestTurns}");
        return TerminationType.SUCCESS;
    }
}

internal sealed class NoStrategicActionTask : BehaviourTask
{
    public override TerminationType Run()
    {
        Debug.Log("[IA ESTRATEGICA] No hay una captura viable. Las otras ramas se incorporaran en siguientes fases.");
        return TerminationType.SUCCESS;
    }
}
