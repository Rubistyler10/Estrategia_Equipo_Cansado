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
        // Si Global ha reservado la unidad para recolectar, conserva la casilla.
        // El bloqueo de ataque desde zonas de recursos se aplica a ambos jugadores
        // en AnimalUnit.CanAttack(), incluso si Global no la ha reservado.
        if (global != null && global.SharedBlackboard != null &&
            global.SharedBlackboard.TryGetResourceHoldOrder(unit, out var hold) &&
            hold.node == unit.CurrentNode)
        {
            Debug.Log($"[IA INDIVIDUAL][MANTENER RECURSO] {unit.name} en ({hold.node.gridX}, {hold.node.gridZ}) | prioridad {hold.priority}");
            return null; // Mantener la posicion es una accion valida este turno.
        }

        var context = new StrategicAIContext(turns, global, 2, unit);
        var read = new ReadStrategicOrdersTask(context);
        read.BindBlackboard(global.SharedBlackboard);
        if (read.Run() != BehaviourTask.TerminationType.SUCCESS) return null;
        var enemyUnits = FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None)
            .Where(other => other != null && other.isActiveAndEnabled &&
                !other.IsDead && other.CurrentHealth > 0 && other.CurrentNode != null &&
                other.TryGetComponent<PlayerOwnership>(out var enemyOwner) && enemyOwner.playerId != 2)
            .ToArray();
        var options = new List<(Objective type, Data data, float score)>();
        void Add(Objective type, Data data)
        {
            var node = data.targetUnit != null ? data.targetUnit.CurrentNode : data.targetTile;
            if (node == null) return;

            // Una defensa sin amenaza no debe inmovilizar a una tropa cuando
            // el mando global ha ordenado atacar o capturar.
            if (type == Objective.IncreaseDefence &&
                global.LastDecision != GlobalAIController.StrategicDecision.Defend &&
                global.LastDecision != GlobalAIController.StrategicDecision.PrepareDefense)
                return;
            // Proteger un recolector no implica aparcar una escolta junto a el
            // si no existe un enemigo que amenace esa posicion.
            if (type == Objective.DefendAllyUnit &&
                !enemyUnits.Any(enemy =>
                    SelectCombatObjectiveTask.Distance(enemy.CurrentNode, node) <= 3))
                return;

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
        foreach (var enemy in enemyUnits)
            Add(Objective.FocusEnemyUnit, new Data(50, 1, turns.turnNumber, enemy.CurrentNode, 0, enemy));
        foreach (var b in FindObjectsByType<PlayerBase>(FindObjectsSortMode.None))
            if (!b.IsDestroyed)
                Add(b.playerId == 2 ? Objective.IncreaseDefence : Objective.FocusTile,
                    new Data(b.playerId == 2 ? 35 : 50, 1, turns.turnNumber, b.CurrentNode, 3));
        var weightedBranches = new List<WeightedSelector.WeightedTask>();
        foreach (var option in options.OrderByDescending(o => o.score).ThenBy(o => o.type)
                     .ThenBy(o => o.data.targetTile?.gridX ?? 0).ThenBy(o => o.data.targetTile?.gridZ ?? 0))
        {
            if (option.score <= 0f) continue;
            BehaviourTask task = option.type == Objective.ControlArea
                ? new SelectResourceCollectorTask(context, option.data.targetTile)
                : new SelectCombatObjectiveTask(context, option.type, option.data);
            weightedBranches.Add(new WeightedSelector.WeightedTask(
                task,
                option.type,
                Weight(unit.animalType, option.type)));
        }
        weightedBranches.Add(new WeightedSelector.WeightedTask(
            new NoStrategicActionTask(),
            Objective.ExpandInfluence,
            0.25f));
        root = new WeightedSelector(
            objective => Weight(unit.animalType, objective),
            weightedBranches.ToArray());
        root.BindBlackboard(global.SharedBlackboard);
        root.Run();
        Debug.Log(context.SelectedUnit != null
            ? $"[IA INDIVIDUAL] {unit.name} decide {context.SelectedObjective}"
            : $"[IA INDIVIDUAL] {unit.name} sin accion viable");
        if (context.SelectedUnit == unit) return context;

        // Si no pudo realizar ningun objetivo, al menos devuelve un ataque
        // inmediato si ya hay un enemigo en rango (sin movimiento previo).
        return ChooseAttackInPlace(turns, global, unit);
    }

    private static StrategicAIContext ChooseAttackInPlace(
        TurnManager turns, GlobalAIController global, AnimalUnit unit)
    {
        if (unit == null || unit.CurrentNode == null || !unit.CanAttack()) return null;
        var enemy = Object.FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None)
            .Where(other => other != null && other.isActiveAndEnabled &&
                !other.IsDead && other.CurrentHealth > 0 && other.CurrentNode != null &&
                other.TryGetComponent<PlayerOwnership>(out var owner) && owner.playerId != 2 &&
                SelectCombatObjectiveTask.Distance(unit.CurrentNode, other.CurrentNode) <= unit.attackRange)
            // Primero un rival eliminable, luego el que reciba mas dano.
            .OrderByDescending(other => other.CurrentHealth <= Mathf.Max(0, unit.attack - other.defense))
            .ThenByDescending(other => Mathf.Max(0, unit.attack - other.defense))
            .ThenBy(other => other.CurrentHealth)
            .ThenBy(other => other.CurrentNode.gridX)
            .ThenBy(other => other.CurrentNode.gridZ)
            .FirstOrDefault();

        PlayerBase enemyBase = null;
        if (enemy == null)
            enemyBase = Object.FindObjectsByType<PlayerBase>(FindObjectsSortMode.None)
                .FirstOrDefault(b => b != null && !b.IsDestroyed && b.playerId != 2 &&
                    b.CurrentNode != null &&
                    SelectCombatObjectiveTask.Distance(unit.CurrentNode, b.CurrentNode) <= unit.attackRange);
        if (enemy == null && enemyBase == null) return null;

        var result = new StrategicAIContext(turns, global, 2, unit);
        result.SelectedUnit = unit;
        result.SelectedObjective = enemy != null ? Objective.FocusEnemyUnit : Objective.FocusTile;
        result.Destination = unit.CurrentNode;
        result.TacticalPath = new List<GridNode> { unit.CurrentNode };
        result.EnemyTarget = enemy;
        result.BaseTarget = enemyBase;
        return result;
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
