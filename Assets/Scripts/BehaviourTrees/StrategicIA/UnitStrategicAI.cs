using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Objective = Blackboard.ObjectiveTypes;
using Data = Blackboard.ObjectiveData;

// One independent decision tree and context per AI-controlled animal.
[DisallowMultipleComponent]
[RequireComponent(typeof(AnimalUnit))]
public sealed class UnitStrategicAI : MonoBehaviour
{
    [SerializeField] private bool useSpeciesDefaults = true;
    [SerializeField, Min(0f)] private float attackWeight = 1f;
    [SerializeField, Min(0f)] private float defenceWeight = 1f;
    [SerializeField, Min(0f)] private float resourceWeight = 1f;
    [SerializeField, Min(0f)] private float supportWeight = 1f;
    private BehaviourTask root;

    internal StrategicAIContext Decide(TurnManager turns, GlobalAIController global)
    {
        var unit = GetComponent<AnimalUnit>();
        if (!TryGetComponent<PlayerOwnership>(out var owner) || owner.playerId != 2 ||
            !turns.CanUnitAct(unit) || unit.CurrentNode == null || unit.IsDead) return null;
        var context = new StrategicAIContext(turns, global, 2, unit);
        var read = new ReadStrategicOrdersTask(context);
        read.BindBlackboard(global.SharedBlackboard);
        if (read.Run() != BehaviourTask.TerminationType.SUCCESS) return null;
        var options = new List<(Objective type, Data data, float score)>();
        void Add(Objective type, Data data)
        {
            var node = data.targetUnit != null ? data.targetUnit.CurrentNode : data.targetTile;
            if (node == null) return;
            float distance = SelectCombatObjectiveTask.Distance(unit.CurrentNode, node);
            float health = (float)unit.CurrentHealth / Mathf.Max(1, unit.maxHealth);
            float score = data.priority * Weight(unit.animalType, type) / (1f + distance * 0.06f);
            if (type == Objective.ControlArea && node == unit.CurrentNode) score *= 1.35f;
            if (type == Objective.FocusEnemyUnit || type == Objective.FocusTile) score *= Mathf.Lerp(0.55f, 1f, health);
            if (type == Objective.IncreaseDefence) score *= Mathf.Lerp(1.25f, 1f, health);
            options.Add((type, data, score));
        }
        // Global priorities are suggestions, not assignments.
        foreach (var entry in context.Objectives)
            if (entry.Key == Objective.ControlArea || entry.Key == Objective.FocusTile ||
                entry.Key == Objective.FocusEnemyUnit || entry.Key == Objective.IncreaseDefence ||
                entry.Key == Objective.DefendAllyUnit) Add(entry.Key, entry.Value);
        // Local alternatives remain available even if Global publishes only one goal.
        foreach (var zone in FindObjectsByType<ResourceZone>(FindObjectsSortMode.None))
            Add(Objective.ControlArea, new Data(45, 1, turns.turnNumber, zone.GetNode()));
        foreach (var enemy in FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None))
            if (!enemy.IsDead && enemy.CurrentHealth > 0 && enemy.TryGetComponent<PlayerOwnership>(out var e) && e.playerId != 2)
                Add(Objective.FocusEnemyUnit, new Data(50, 1, turns.turnNumber, enemy.CurrentNode, 0, enemy));
        foreach (var b in FindObjectsByType<PlayerBase>(FindObjectsSortMode.None))
            if (!b.IsDestroyed)
                Add(b.playerId == 2 ? Objective.IncreaseDefence : Objective.FocusTile,
                    new Data(b.playerId == 2 ? 35 : 50, 1, turns.turnNumber, b.CurrentNode, 3));
        var branches = new List<BehaviourTask>();
        foreach (var option in options.OrderByDescending(o => o.score).ThenBy(o => o.type)
                     .ThenBy(o => o.data.targetTile?.gridX ?? 0).ThenBy(o => o.data.targetTile?.gridZ ?? 0))
        {
            if (option.score <= 0f) continue;
            BehaviourTask task = option.type == Objective.ControlArea
                ? new SelectResourceCollectorTask(context, option.data.targetTile)
                : new SelectCombatObjectiveTask(context, option.type, option.data);
            branches.Add(task);
        }
        branches.Add(new NoStrategicActionTask());
        root = new Selector(branches.ToArray());
        root.BindBlackboard(global.SharedBlackboard);
        root.Run();
        Debug.Log(context.SelectedUnit != null
            ? $"[IA INDIVIDUAL] {unit.name} decide {context.SelectedObjective}"
            : $"[IA INDIVIDUAL] {unit.name} sin accion viable");
        return context.SelectedUnit == unit ? context : null;
    }

    private float Weight(AnimalType type, Objective objective)
    {
        if (!useSpeciesDefaults)
            return objective == Objective.ControlArea ? resourceWeight :
                objective == Objective.IncreaseDefence ? defenceWeight :
                objective == Objective.DefendAllyUnit ? supportWeight : attackWeight;
        // attack, defence, resources, support
        Vector4 w = type switch
        {
            AnimalType.Jabali => new Vector4(1.4f, 1.1f, 0.7f, 0.8f),
            AnimalType.Tigre => new Vector4(1.8f, 0.7f, 0.4f, 0.8f),
            AnimalType.Gorila => new Vector4(1.1f, 1.6f, 0.5f, 1.4f),
            AnimalType.Cocodrilo => new Vector4(1.5f, 1.2f, 0.6f, 0.8f),
            AnimalType.Camello => new Vector4(0.5f, 0.7f, 1.8f, 0.9f),
            _ => Vector4.one
        };
        return objective == Objective.ControlArea ? w.z : objective == Objective.IncreaseDefence ? w.y :
            objective == Objective.DefendAllyUnit ? w.w : w.x;
    }
}
