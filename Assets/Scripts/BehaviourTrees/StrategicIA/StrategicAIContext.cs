using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Datos compartidos por las tareas del arbol durante un turno.
internal sealed class StrategicAIContext
{
    public readonly TurnManager Turns;
    public readonly GlobalAIController Global;
    public readonly int PlayerId;
    public readonly List<KeyValuePair<Blackboard.ObjectiveTypes, Blackboard.ObjectiveData>> Objectives = new();
    public readonly HashSet<AnimalUnit> Reserved = new();
    public readonly HashSet<AnimalUnit> UsedUnits = new();
    public readonly HashSet<Blackboard.ObjectiveTypes> CompletedObjectives = new();
    public AnimalUnit SelectedUnit;
    public GridNode Destination;
    public List<GridNode> TacticalPath;
    public Blackboard.ObjectiveTypes SelectedObjective;
    public AnimalUnit TargetUnit;
    public PlayerBase TargetBase;

    public StrategicAIContext(TurnManager turns, GlobalAIController global, int playerId)
    {
        Turns = turns;
        Global = global;
        PlayerId = playerId;
    }

    public bool IsActive => Turns != null && !Turns.IsGameOver && Turns.IsPlayersTurn(PlayerId);

    public IEnumerable<AnimalUnit> AvailableUnits()
    {
        return Object.FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None)
            .Where(u => u.isActiveAndEnabled && u.CurrentNode != null && !u.IsDead &&
                        u.CurrentHealth > 0 && u.CanMove() &&
                        !Reserved.Contains(u) && !UsedUnits.Contains(u) &&
                        Turns.CanUnitAct(u))
            .OrderBy(u => u.CurrentNode.gridX).ThenBy(u => u.CurrentNode.gridZ);
    }
}
