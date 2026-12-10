using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Datos compartidos por las tareas del arbol durante un turno.
internal sealed class StrategicAIContext
{
    public readonly TurnManager Turns;
    public readonly GlobalAIController Global;
    public readonly int PlayerId;
    public readonly AnimalUnit ActingUnit;
    public readonly List<KeyValuePair<Blackboard.ObjectiveTypes, Blackboard.ObjectiveData>> Objectives = new();
    public readonly HashSet<AnimalUnit> Reserved = new();
    public readonly HashSet<AnimalUnit> StartingUnits = new();
    public readonly HashSet<AnimalUnit> Assigned = new();
    public readonly HashSet<Blackboard.ObjectiveTypes> Attempted = new();
    public bool Recruited;
    public float AttackRiskWeight = 1f;
    public AnimalUnit EnemyTarget;
    public PlayerBase BaseTarget;
    public Blackboard.ObjectiveTypes SelectedObjective;
    public AnimalUnit SelectedUnit;

    public void ClearSelection()
    {
        SelectedUnit = null;
        Destination = null;
        TacticalPath = null;
        EnemyTarget = null;
        BaseTarget = null;
    }
    public GridNode Destination;
    public List<GridNode> TacticalPath;

    public StrategicAIContext(TurnManager turns, GlobalAIController global, int playerId, AnimalUnit actingUnit = null)
    {
        Turns = turns;
        Global = global;
        PlayerId = playerId;
        ActingUnit = actingUnit;
        foreach (var unit in Object.FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None))
            if ((actingUnit == null || unit == actingUnit) && turns.CanUnitAct(unit)) StartingUnits.Add(unit);
    }

    public bool IsActive => Turns != null && !Turns.IsGameOver && Turns.IsPlayersTurn(PlayerId);

    public IEnumerable<AnimalUnit> AvailableUnits()
    {
        return Object.FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None)
            .Where(u => StartingUnits.Contains(u) && u.isActiveAndEnabled && u.CurrentNode != null && !u.IsDead &&
                        u.CurrentHealth > 0 && (u.CanMove() || u.CanAttack()) && !Reserved.Contains(u) && !Assigned.Contains(u) && Turns.CanUnitAct(u))
            .OrderBy(u => u.CurrentNode.gridX).ThenBy(u => u.CurrentNode.gridZ);
    }
}
