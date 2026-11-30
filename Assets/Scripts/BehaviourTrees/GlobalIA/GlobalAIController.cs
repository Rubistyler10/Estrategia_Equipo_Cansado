using System;
using UnityEngine;

/// <summary>
/// IA Global de Wild Wars (Nerea): publica objetivos simultaneos.
/// No mueve, recluta, ataca ni finaliza turnos.
/// Usa Blackboard y BehaviourTask del equipo.
/// </summary>
public class GlobalAIController : MonoBehaviour
{
    [Header("Referencias")]
    public TurnManager turnManager;
    public GridManager gridManager;
    public InfluenceMap influenceMap;
    public ResourceManager resourceManager;

    [Header("IA Global")]
    [Range(1, 2)] public int aiPlayerId = 2;
    public bool evaluateAutomatically = true;
    public bool showDecisionLogs = true;

    [Header("Defensa preventiva")]
    [Min(1)] public int baseAlertDistance = 8;
    [Min(1)] public int baseEmergencyDistance = 4;
    [Min(0f)] public float baseDangerInfluence = 3f;

    [Header("Recursos: solo si compensan")]
    [Min(0)] public int maxDistanceToResource = 12;
    [Min(0)] public int maxDetourToResource = 8;
    [Min(0f)] public float targetPersistenceBonus = 3f;
    [Min(0f)] public float maxEnemyInfluenceOnResource = 4f;
    [Min(0f)] public float resourceDangerWeight = 2f;
    [Min(0)] public int lowFoodThreshold = 7;

    [Header("Conservar recursos ya conquistados")]
    [Min(0)] public int maxResourceCollectors = 2;
    [Min(0)] public int minUnitsReservedForCombat = 2;
    [Min(0)] public int maxCollectorsDuringEmergency = 1;
    [Min(0)] public int abandonResourceWhenEnemyAtDistance = 1;
    [Min(0f)] public float maxEnemyInfluenceToHold = 5f;
    [Min(1)] public int resourceHoldBasePriority = 80;

    [Header("Necesidad de refuerzos")]
    [Min(1)] public int desiredArmySize = 5;
    [Min(0)] public int cheapestRecruitCost = 4;

    [Header("Pesos para futura personalidad (Ruben)")]
    [Range(0.5f, 2f)] public float defenseWeight = 1f;
    [Range(0.5f, 2f)] public float attackWeight = 1f;
    [Range(0.5f, 2f)] public float resourceWeight = 1f;
    [Range(0.5f, 2f)] public float expansionWeight = 1f;

    // Ruben podra cambiar estos pesos sin tocar el arbol ni la Blackboard.
    // No introducimos azar aqui: los pesos se utilizan en las prioridades.
    public void SetPersonalityWeights(float defense, float attack,
        float resource, float expansion)
    {
        defenseWeight = Mathf.Clamp(defense, 0.5f, 2f);
        attackWeight = Mathf.Clamp(attack, 0.5f, 2f);
        resourceWeight = Mathf.Clamp(resource, 0.5f, 2f);
        expansionWeight = Mathf.Clamp(expansion, 0.5f, 2f);
    }

    private static int Weighted(int priority, float weight)
    {
        return Mathf.Clamp(Mathf.RoundToInt(priority * weight), 1, 200);
    }

    public enum StrategicDecision { None, Defend, Capture, Attack, PrepareDefense }
    public StrategicDecision LastDecision { get; private set; }
    public bool NeedsReinforcements { get; private set; }
    public bool CanAffordRecruitment { get; private set; }
    public Blackboard SharedBlackboard { get; private set; }
    public event Action<Blackboard> ObjectivesUpdated;

    // La Blackboard del equipo solo permite UNA entrada por ObjectiveTypes.
    // La lista complementaria permite transmitir varias posiciones a mantener
    // SIN modificar la Blackboard de Ruben.
    public struct ResourceHoldOrder
    {
        public readonly GridNode targetNode;
        public readonly AnimalUnit assignedUnit;
        public readonly int priority;
        public ResourceHoldOrder(GridNode node, AnimalUnit unit, int priority)
        {
            targetNode = node;
            assignedUnit = unit;
            this.priority = priority;
        }
    }

    private readonly System.Collections.Generic.List<ResourceHoldOrder> holdOrders =
        new System.Collections.Generic.List<ResourceHoldOrder>();
    public System.Collections.Generic.IReadOnlyList<ResourceHoldOrder> ResourceHoldOrders
        => holdOrders.AsReadOnly();
    public int HeldResourceCount => holdOrders.Count;
    public GridNode CurrentCaptureTarget => bestResourceNode;

    private BehaviourTask root;
    private PlayerBase ownBase;
    private PlayerBase enemyBase;
    private AnimalUnit closestThreat;
    private GridNode bestResourceNode;
    private GridNode previousCaptureTarget;
    private int ownedResourceCount;
    private int releasableResourceCount;
    private bool dangerCritical;
    private bool dangerAlert;
    private int friendlyCount;
    private int enemyCount;
    private int food;
    private int evaluatedTurn = int.MinValue;
    private int evaluatedPlayer = -1;

    private void Awake()
    {
        ResolveReferences();
        SharedBlackboard = new Blackboard(influenceMap, aiPlayerId);

        // Selector de estrategia + una tarea independiente de retencion
        // de recursos. Ambas etapas pertenecen al arbol de comportamiento.
        root = new Sequencer(
            new Selector(
                new Sequencer(new IsCritical(this), new PublishCritical(this)),
                new Sequencer(new IsOnAlert(this), new PublishAlert(this)),
                new PublishNormal(this)
            ),
            new PublishRetentionTask(this)
        );
        root.BindBlackboard(SharedBlackboard);
    }

    private void OnValidate()
    {
        if (baseAlertDistance < baseEmergencyDistance)
            baseAlertDistance = baseEmergencyDistance;
    }

    private void Update()
    {
        if (!evaluateAutomatically || turnManager == null ||
            turnManager.IsGameOver || turnManager.currentPlayerId != aiPlayerId)
            return;

        if (evaluatedTurn == turnManager.turnNumber &&
            evaluatedPlayer == turnManager.currentPlayerId)
            return;

        EvaluateNow();
    }

    [ContextMenu("Evaluar IA Global ahora")]
    public void EvaluateNow()
    {
        ResolveReferences();
        if (turnManager == null || turnManager.IsGameOver ||
            turnManager.currentPlayerId != aiPlayerId ||
            gridManager == null || gridManager.Grid == null)
            return;

        if (!ReadGameState()) return;

        SharedBlackboard.ClearObjectives();
        LastDecision = StrategicDecision.None;
        BehaviourTask.TerminationType result = root.Run();
        if (result != BehaviourTask.TerminationType.SUCCESS) return;

        evaluatedTurn = turnManager.turnNumber;
        evaluatedPlayer = turnManager.currentPlayerId;

        if (showDecisionLogs)
        {
            Debug.Log("[IA GLOBAL] Jugador " + aiPlayerId + " | Turno " + evaluatedTurn +
                " | Decision: " + LastDecision +
                " | Aliados: " + friendlyCount + " | Rivales: " + enemyCount +
                " | Alimentos: " + food +
                " | Reclutar recomendado: " + NeedsReinforcements +
                " | Recursos propios: " + ownedResourceCount +
                " | Mantener: " + HeldResourceCount +
                " | Disponibles para reasignar: " + releasableResourceCount +
                " | Objetivos: " + SharedBlackboard.GetAllObjectives().Count);
            LogObjectives();
        }
        if (showDecisionLogs)
        {
            foreach (ResourceHoldOrder order in holdOrders)
                Debug.Log("[IA GLOBAL][MANTENER RECURSO] " + order.assignedUnit.name +
                    " en (" + order.targetNode.gridX + ", " + order.targetNode.gridZ +
                    ") | prioridad " + order.priority);
        }
        ObjectivesUpdated?.Invoke(SharedBlackboard);
    }

    [ContextMenu("Mostrar objetivos actuales")]
    public void LogObjectives()
    {
        if (SharedBlackboard == null) return;
        foreach (var item in SharedBlackboard.GetAllObjectives())
        {
            Blackboard.ObjectiveData data = item.Value;
            string target = data.targetTile != null
                ? "casilla (" + data.targetTile.gridX + ", " + data.targetTile.gridZ + ")"
                : data.targetUnit != null ? data.targetUnit.name : "general";
            Debug.Log("[IA GLOBAL] " + item.Key + " | prioridad " +
                data.priority + " | " + target);
        }
    }

    private void ResolveReferences()
    {
        if (turnManager == null) turnManager = FindFirstObjectByType<TurnManager>();
        if (gridManager == null) gridManager = FindFirstObjectByType<GridManager>();
        if (influenceMap == null) influenceMap = FindFirstObjectByType<InfluenceMap>();
        if (resourceManager == null) resourceManager = FindFirstObjectByType<ResourceManager>();
    }

    private bool ReadGameState()
    {
        ownBase = null;
        enemyBase = null;
        closestThreat = null;
        bestResourceNode = null;
        holdOrders.Clear();
        ownedResourceCount = 0;
        releasableResourceCount = 0;
        friendlyCount = 0;
        enemyCount = 0;
        dangerCritical = false;
        dangerAlert = false;
        int enemyId = aiPlayerId == 1 ? 2 : 1;

        foreach (PlayerBase baseObject in FindObjectsByType<PlayerBase>(FindObjectsSortMode.None))
        {
            if (!baseObject.isActiveAndEnabled || baseObject.IsDestroyed ||
                baseObject.CurrentNode == null) continue;
            if (baseObject.playerId == aiPlayerId) ownBase = baseObject;
            else if (baseObject.playerId == enemyId) enemyBase = baseObject;
        }
        if (ownBase == null || enemyBase == null) return false;

        // El InfluenceMap original recalcula en LateUpdate. Aqui se pide el
        // estado actualizado una sola vez para esta evaluacion.
        if (influenceMap != null) influenceMap.Recalculate();

        AnimalUnit[] allUnits = FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None);
        int closestDistance = int.MaxValue;
        foreach (AnimalUnit unit in allUnits)
        {
            if (!IsLivingUnit(unit)) continue;
            PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
            if (owner == null) continue;
            if (owner.playerId == aiPlayerId) { friendlyCount++; continue; }
            if (owner.playerId != enemyId) continue;
            enemyCount++;

            int distance = Distance(ownBase.CurrentNode, unit.CurrentNode);
            if (closestThreat == null || distance < closestDistance ||
                (distance == closestDistance && ComesBefore(unit.CurrentNode, closestThreat.CurrentNode)))
            {
                closestThreat = unit;
                closestDistance = distance;
            }
        }

        dangerAlert = closestThreat != null && closestDistance <= baseAlertDistance;
        dangerCritical = closestThreat != null && closestDistance <= baseEmergencyDistance;
        if (influenceMap != null && influenceMap.TryGetInfluence(
            enemyId, ownBase.CurrentNode, out float influence) &&
            influence >= baseDangerInfluence && influence > 0f)
        {
            dangerCritical = true;
            dangerAlert = true;
        }

        food = resourceManager != null ? resourceManager.GetFood(aiPlayerId) : 0;
        NeedsReinforcements = friendlyCount < desiredArmySize ||
                              enemyCount >= friendlyCount + 2;
        CanAffordRecruitment = resourceManager != null && food >= cheapestRecruitCost;

        ResourceZone[] zones = FindObjectsByType<ResourceZone>(FindObjectsSortMode.None);
        // 1) Primero evaluar los recursos propios. Sus recolectores pueden ser
        // reservados para que las otras tareas no los manden a otro sitio.
        BuildResourceHoldOrders(zones, allUnits, enemyId);

        // 2) Buscar recursos nuevos con las UNIDADES NO RESERVADAS.
        // Distancia/desvio aproximados, no A*: la validacion real de rutas
        // queda para la IA Estrategica y el pathfinding.
        float lowestScore = float.PositiveInfinity;
        foreach (ResourceZone zone in zones)
        {
            if (zone == null || !zone.isActiveAndEnabled) continue;
            GridNode node = zone.GetNode();
            if (node == null || !node.isWalkable || node.isOccupied ||
                zone.GetOccupyingPlayer() != 0) continue;

            float enemyInfluence = 0f;
            if (influenceMap != null)
                influenceMap.TryGetInfluence(enemyId, node, out enemyInfluence);
            if (enemyInfluence > maxEnemyInfluenceOnResource) continue;

            foreach (AnimalUnit unit in allUnits)
            {
                if (!IsLivingUnit(unit) || IsReservedCollector(unit)) continue;
                PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
                if (owner == null || owner.playerId != aiPlayerId ||
                    unit.GetTerrainCost(node.terrainType) == int.MaxValue) continue;

                int distanceToResource = Distance(unit.CurrentNode, node);
                if (distanceToResource > maxDistanceToResource) continue;

                int detour = distanceToResource + Distance(node, enemyBase.CurrentNode)
                           - Distance(unit.CurrentNode, enemyBase.CurrentNode);
                if (detour > maxDetourToResource) continue;

                float score = distanceToResource + detour * 2f +
                              Mathf.Max(0f, enemyInfluence) * resourceDangerWeight;
                // Preferir el objetivo anterior si sigue siendo seguro y
                // razonable, evitando cambios de destino por diferencias minimas.
                if (node == previousCaptureTarget)
                    score -= targetPersistenceBonus;

                if (bestResourceNode == null || score < lowestScore - 0.001f ||
                    (Mathf.Abs(score - lowestScore) <= 0.001f &&
                     ComesBefore(node, bestResourceNode)))
                {
                    bestResourceNode = node;
                    lowestScore = score;
                }
            }
        }
        previousCaptureTarget = bestResourceNode;
        return true;
    }

    private sealed class HoldCandidate
    {
        public GridNode node;
        public AnimalUnit animal;
        public float risk;
    }

    private void BuildResourceHoldOrders(ResourceZone[] zones,
        AnimalUnit[] units, int enemyId)
    {
        var candidates = new System.Collections.Generic.List<HoldCandidate>();
        foreach (ResourceZone zone in zones)
        {
            if (zone == null || !zone.isActiveAndEnabled ||
                zone.GetOccupyingPlayer() != aiPlayerId) continue;
            GridNode node = zone.GetNode();
            if (node == null || node.occupant == null) continue;
            AnimalUnit animal = node.occupant.GetComponent<AnimalUnit>();
            if (!IsLivingUnit(animal) || animal.CurrentNode != node) continue;
            ownedResourceCount++;

            float enemyInfluence = 0f;
            if (influenceMap != null)
                influenceMap.TryGetInfluence(enemyId, node, out enemyInfluence);

            int nearestEnemy = int.MaxValue;
            foreach (AnimalUnit other in units)
            {
                if (!IsLivingUnit(other)) continue;
                PlayerOwnership owner = other.GetComponent<PlayerOwnership>();
                if (owner == null || owner.playerId != enemyId) continue;
                nearestEnemy = Mathf.Min(nearestEnemy,
                    Distance(node, other.CurrentNode));
            }

            // Una zona amenazada no se conserva a toda costa: dejamos a
            // Tomás libertad para retirar al recolector o protegerlo.
            if (enemyInfluence > maxEnemyInfluenceToHold ||
                nearestEnemy <= abandonResourceWhenEnemyAtDistance)
                continue;

            candidates.Add(new HoldCandidate {
                node = node, animal = animal, risk = enemyInfluence
            });
        }

        // Orden fijo y reproducible: primero las mas seguras,
        // despues coordenadas. Independiente del orden del motor Unity.
        candidates.Sort((a, b) => {
            int cmp = a.risk.CompareTo(b.risk);
            return cmp != 0 ? cmp :
                a.node.gridX != b.node.gridX
                ? a.node.gridX.CompareTo(b.node.gridX)
                : a.node.gridZ.CompareTo(b.node.gridZ);
        });

        // Si solo queda un recolector y la base esta segura, preferimos
        // conservarlo antes que abandonar una fuente de comida gratuita.
        int minimumIfSafe = !dangerCritical && candidates.Count > 0 ? 1 : 0;
        int slots = Mathf.Min(maxResourceCollectors,
            Mathf.Max(minimumIfSafe, friendlyCount - minUnitsReservedForCombat));
        if (dangerCritical)
            slots = Mathf.Min(slots, maxCollectorsDuringEmergency);

        int priority = Weighted(resourceHoldBasePriority +
            (food < lowFoodThreshold ? 10 : 0), resourceWeight);
        if (dangerCritical) priority = Mathf.Min(90, priority);

        for (int i = 0; i < Mathf.Min(slots, candidates.Count); i++)
        {
            var candidate = candidates[i];
            holdOrders.Add(new ResourceHoldOrder(
                candidate.node, candidate.animal, priority));
        }
        releasableResourceCount = ownedResourceCount - holdOrders.Count;
    }

    private bool IsReservedCollector(AnimalUnit animal)
    {
        foreach (var instruction in holdOrders)
            if (instruction.assignedUnit == animal) return true;
        return false;
    }

    private void PublishOrders(int defencePriority, int threatPriority,
        int attackPriority, int capturePriority, int expansionPriority)
    {
        int turn = turnManager.turnNumber;
        // Base rival: SIEMPRE presente, aunque existan alimentos sin capturar.
        SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.FocusTile,
            Weighted(attackPriority, attackWeight), 1, turn, targetTile: enemyBase.CurrentNode,
            overrideExisting: true);
        SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.IncreaseAggression,
            Weighted(Mathf.Max(1, attackPriority - 30), attackWeight), 1, turn,
            overrideExisting: true);

        if (defencePriority > 0)
        {
            // En emergencia no permitimos que una personalidad agresiva
            // convierta la defensa obligatoria de la base en secundaria.
            int finalDefence = Weighted(defencePriority, defenseWeight);
            if (dangerCritical) finalDefence = Mathf.Max(150, finalDefence);
            SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.IncreaseDefence,
                finalDefence, 1, turn, targetTile: ownBase.CurrentNode,
                targetAreaRadius: baseAlertDistance, overrideExisting: true);
            if (closestThreat != null)
                SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.FocusEnemyUnit,
                    dangerCritical ? Mathf.Max(135, Weighted(threatPriority, defenseWeight))
                                   : Weighted(threatPriority, defenseWeight),
                    1, turn, targetUnit: closestThreat,
                    overrideExisting: true);
        }

        if (bestResourceNode != null)
        {
            int priority = food < lowFoodThreshold
                ? Mathf.Min(90, capturePriority + 25) : capturePriority;
            priority = Weighted(priority, resourceWeight);
            if (dangerCritical) priority = Mathf.Min(priority, 100);
            SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.ControlArea,
                priority, 1, turn, targetTile: bestResourceNode,
                overrideExisting: true);
        }

        // ExpandInfluence expresa necesidad de incrementar presencia propia.
        // No es una orden literal de reclutar. La IA Estrategica decidira
        // si puede pagar y crear una unidad, usando NeedsReinforcements.
        if (NeedsReinforcements)
        {
            int priority = friendlyCount == 0 ? 110 :
                (CanAffordRecruitment ? Mathf.Max(expansionPriority, 85) : expansionPriority);
            priority = Weighted(priority, expansionWeight);
            if (dangerCritical) priority = Mathf.Min(priority, 120);
            SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.ExpandInfluence,
                priority, 1, turn, targetTile: ownBase.CurrentNode,
                overrideExisting: true);
        }
    }

    // Tarea de arbol distinta de las ramas ofensiva/defensiva:
    // publica una orden compatible para proteger al primer recolector.
    // Las instrucciones de quedarse quieto para TODOS estan en holdOrders.
    private void PublishResourceRetentionOrders()
    {
        if (holdOrders.Count == 0) return;
        ResourceHoldOrder collector = holdOrders[0];
        SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.DefendAllyUnit,
            collector.priority, 1, turnManager.turnNumber,
            targetTile: collector.targetNode,
            targetUnit: collector.assignedUnit,
            overrideExisting: true);
    }

    private void MakeCriticalPlan()
    {
        PublishOrders(100, 90, 40, 20, 70);
        LastDecision = StrategicDecision.Defend;
    }

    private void MakeAlertPlan()
    {
        PublishOrders(80, 70, 65, 50, 75);
        LastDecision = StrategicDecision.PrepareDefense;
    }

    private void MakeNormalPlan()
    {
        PublishOrders(0, 0, 80, 60, 70);
        LastDecision = bestResourceNode != null && food < lowFoodThreshold
            ? StrategicDecision.Capture : StrategicDecision.Attack;
    }

    private static bool IsLivingUnit(AnimalUnit unit) =>
        unit != null && unit.isActiveAndEnabled && !unit.IsDead &&
        unit.CurrentHealth > 0 && unit.CurrentNode != null;

    private static int Distance(GridNode a, GridNode b) =>
        Mathf.Max(Mathf.Abs(a.gridX - b.gridX), Mathf.Abs(a.gridZ - b.gridZ));

    private static bool ComesBefore(GridNode a, GridNode b) =>
        a.gridX < b.gridX || (a.gridX == b.gridX && a.gridZ < b.gridZ);

    private sealed class IsCritical : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public IsCritical(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run() => ai.dangerCritical
            ? TerminationType.SUCCESS : TerminationType.FAILURE;
    }
    private sealed class IsOnAlert : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public IsOnAlert(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run() => ai.dangerAlert
            ? TerminationType.SUCCESS : TerminationType.FAILURE;
    }
    private sealed class PublishRetentionTask : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public PublishRetentionTask(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run()
        {
            ai.PublishResourceRetentionOrders();
            return TerminationType.SUCCESS;
        }
    }
    private sealed class PublishCritical : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public PublishCritical(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run()
        { ai.MakeCriticalPlan(); return TerminationType.SUCCESS; }
    }
    private sealed class PublishAlert : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public PublishAlert(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run()
        { ai.MakeAlertPlan(); return TerminationType.SUCCESS; }
    }
    private sealed class PublishNormal : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public PublishNormal(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run()
        { ai.MakeNormalPlan(); return TerminationType.SUCCESS; }
    }
}
