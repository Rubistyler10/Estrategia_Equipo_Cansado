using System;
using UnityEngine;

/// <summary>
/// IA Global de Wild Wars (Nerea): publica objetivos simultaneos.
/// No mueve, ataca ni finaliza turnos. Decide y ejecuta el reclutamiento.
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
    [Min(0)] public int cheapestRecruitCost = 4; // Fallback si falta UnitSpawner.
    [Header("Reclutamiento global (no lo decide cada unidad)")]
    public bool recruitAutomatically = false; // PASO 1: dejar falso hasta retirar la compra duplicada de la IA Estrategica.
    [Tooltip("En ausencia de amenaza, ahorra para el animal elegido en vez de comprar siempre el mas barato.")]
    public bool saveForPreferredRecruit = true;
    [Tooltip("Bonificacion para elegir cocodrilo cuando el objetivo requiere atravesar agua o disputar una zona acuatica.")]
    [Min(0f)] public float crocodileWaterBonus = 16f;
    [Tooltip("Al menos esta cantidad de tropas antes de ahorrar para un camello. Con 1 unidad propia ya puede priorizar economia si no hay peligro.")]
    [Min(0)] public int minCombatUnitsBeforeCamel = 1;
    [Tooltip("Deja de priorizar camellos cuando hay suficientes recolectores ocupando recursos.")]
    [Min(0)] public int desiredOccupiedResources = 2;

    [Header("Pesos de personalidad global")]
    [Range(0.5f, 2f)] public float defenseWeight = 1f;
    [Range(0.5f, 2f)] public float attackWeight = 1f;
    [Range(0.5f, 2f)] public float resourceWeight = 1f;
    [Range(0.5f, 2f)] public float expansionWeight = 1f;

    // Estos pesos se copian a la Blackboard al iniciar y tambien pueden
    // actualizarse en ejecucion mediante SetPersonalityWeights.
    public void SetPersonalityWeights(float defense, float attack,
        float resource, float expansion)
    {
        defenseWeight = Mathf.Clamp(defense, 0.5f, 2f);
        attackWeight = Mathf.Clamp(attack, 0.5f, 2f);
        resourceWeight = Mathf.Clamp(resource, 0.5f, 2f);
        expansionWeight = Mathf.Clamp(expansion, 0.5f, 2f);
        if (SharedBlackboard != null)
            SyncObjectiveWeightsToBlackboard();
    }

    private static int Weighted(int priority, float weight)
    {
        return Mathf.Clamp(Mathf.RoundToInt(priority * weight), 1, 200);
    }

    public enum StrategicDecision { None, Defend, Capture, Attack, PrepareDefense }
    public StrategicDecision LastDecision { get; private set; }
    public bool NeedsReinforcements { get; private set; }
    public bool CanAffordRecruitment { get; private set; }
    public AnimalType? PlannedRecruitType { get; private set; }
    public AnimalType? LastRecruitedType { get; private set; }
    public string RecruitmentStatus { get; private set; } = "Sin evaluar";
    public Blackboard SharedBlackboard { get; private set; }
    public event Action<Blackboard> ObjectivesUpdated;

    // Compatibilidad con scripts anteriores: conservamos ResourceHoldOrders.
    // Desde este paso, las mismas reservas se publican tambien en la Blackboard,
    // que permite consultar varias unidades y casillas de recoleccion.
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
            new PublishRetentionTask(this),
            new RecruitGlobalUnitTask(this)
        );
        root.BindBlackboard(SharedBlackboard);
    }

    private void Start()
    {
        SyncObjectiveWeightsToBlackboard();
    }

    private void SyncObjectiveWeightsToBlackboard()
    {
        if (SharedBlackboard == null) return;

        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.IncreaseDefence, defenseWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.FocusEnemyUnit, defenseWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.DefendAllyUnit, defenseWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.MaintainResource, resourceWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.ControlArea, resourceWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.FocusTile, attackWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.IncreaseAggression, attackWeight);
        SharedBlackboard.SetObjectiveWeight(
            Blackboard.ObjectiveTypes.ExpandInfluence, expansionWeight);
    }

    private void OnValidate()
    {
        if (baseAlertDistance < baseEmergencyDistance)
            baseAlertDistance = baseEmergencyDistance;
    }

    [ContextMenu("Evaluar IA Global ahora")]
    public void EvaluateNow()
    {
        ResolveReferences();
        if (turnManager == null || turnManager.IsGameOver ||
            turnManager.currentPlayerId != aiPlayerId ||
            gridManager == null || gridManager.Grid == null)
            return;

        // El controlador estrategico llama a EvaluateNow al comenzar el turno.
        // Evitamos reevaluar y reclutar dos veces en el mismo turno.
        if (evaluatedTurn == turnManager.turnNumber &&
            evaluatedPlayer == turnManager.currentPlayerId)
            return;

        LastRecruitedType = null;
        PlannedRecruitType = null;
        RecruitmentStatus = "Sin reclutamiento necesario";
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
                " | Objetivos: " + SharedBlackboard.GetAllObjectives().Count +
                " | Reclutamiento: " + RecruitmentStatus);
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
            if (data.recruitType.HasValue)
                target = data.recruitType.Value + " | coste " +
                    data.requiredFood + " alimentos";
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
            enemyId, InfluenceLayer.Threat,
            ownBase.CurrentNode, out float influence) &&
            influence >= baseDangerInfluence && influence > 0f)
        {
            dangerCritical = true;
            dangerAlert = true;
        }

        food = resourceManager != null ? resourceManager.GetFood(aiPlayerId) : 0;
        NeedsReinforcements = friendlyCount < desiredArmySize ||
                              enemyCount >= friendlyCount + 2;
        // Se comprueban costes reales del spawner, no solo el coste estimado.
        UnitSpawner spawner = turnManager != null ? turnManager.unitSpawner : null;
        CanAffordRecruitment = resourceManager != null &&
            food >= GetCheapestAvailableRecruitCost(spawner);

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
                influenceMap.TryGetInfluence(
                    enemyId, InfluenceLayer.Threat, node, out enemyInfluence);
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

                float resourceValue = Mathf.Max(0, zone.foodPerTurn);
                float friendlySupport = 0f;
                if (influenceMap != null)
                {
                    influenceMap.TryGetInfluence(aiPlayerId,
                        InfluenceLayer.ResourceValue, node, out resourceValue);
                    influenceMap.TryGetInfluence(aiPlayerId,
                        InfluenceLayer.Support, node, out friendlySupport);
                }
                // Capas independientes: amenaza, apoyo propio y valor economico.
                float score = distanceToResource + detour * 2f +
                    Mathf.Max(0f, enemyInfluence - friendlySupport * 0.25f) *
                        resourceDangerWeight - resourceValue;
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
                influenceMap.TryGetInfluence(
                    enemyId, InfluenceLayer.Threat, node, out enemyInfluence);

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

    private struct RecruitCandidate
    {
        public AnimalType type;
        public int cost;
        public float score;
        public GameObject prefab;
    }

    private static int GetCheapestAvailableRecruitCost(UnitSpawner spawner)
    {
        if (spawner == null) return int.MaxValue;
        int minimum = int.MaxValue;
        foreach (AnimalType type in (AnimalType[])Enum.GetValues(typeof(AnimalType)))
        {
            GameObject prefab = GetRecruitPrefab(spawner, type);
            if (prefab == null || prefab.GetComponent<AnimalUnit>() == null ||
                prefab.GetComponent<PlayerOwnership>() == null) continue;
            int cost = GetRecruitCost(spawner, type);
            if (cost >= 0) minimum = Mathf.Min(minimum, cost);
        }
        return minimum;
    }

    private static GameObject GetRecruitPrefab(UnitSpawner spawner, AnimalType type)
    {
        if (spawner == null) return null;
        switch (type)
        {
            case AnimalType.Jabali: return spawner.jabaliPrefab;
            case AnimalType.Tigre: return spawner.tigrePrefab;
            case AnimalType.Gorila: return spawner.gorilaPrefab;
            case AnimalType.Cocodrilo: return spawner.cocodriloPrefab;
            case AnimalType.Camello: return spawner.camelloPrefab;
            default: return null;
        }
    }

    private static int GetRecruitCost(UnitSpawner spawner, AnimalType type)
    {
        switch (type)
        {
            case AnimalType.Jabali: return spawner.costeJabali;
            case AnimalType.Tigre: return spawner.costeTigre;
            case AnimalType.Gorila: return spawner.costeGorila;
            case AnimalType.Cocodrilo: return spawner.costeCocodrilo;
            case AnimalType.Camello: return spawner.costeCamello;
            default: return -1;
        }
    }

    // Heuristica de interes acuatico (0..1): NO calcula una ruta ni
    // sustituye el Dijkstra de Shary. Solo influye en la composicion.
    private float CalculateAquaticNeed(bool needDefence)
    {
        if (gridManager == null || gridManager.Grid == null) return 0f;

        GridNode target = needDefence && closestThreat != null
            ? closestThreat.CurrentNode
            : bestResourceNode != null ? bestResourceNode
            : enemyBase != null ? enemyBase.CurrentNode : null;
        if (target == null) return 0f;
        if (target.terrainType == TerrainType.Water) return 1f;

        GridNode origin = ownBase != null ? ownBase.CurrentNode : null;
        int closest = int.MaxValue;
        foreach (AnimalUnit unit in FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None))
        {
            if (!IsLivingUnit(unit)) continue;
            PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
            if (owner == null || owner.playerId != aiPlayerId) continue;
            int distance = Distance(unit.CurrentNode, target);
            if (distance < closest)
            {
                closest = distance;
                origin = unit.CurrentNode;
            }
        }
        if (origin != null)
        {
            int steps = Distance(origin, target);
            for (int i = 1; i < steps; i++)
            {
                float t = (float)i / steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(origin.gridX, target.gridX, t));
                int z = Mathf.RoundToInt(Mathf.Lerp(origin.gridZ, target.gridZ, t));
                GridNode n = gridManager.GetNode(x, z);
                if (n != null && n.terrainType == TerrainType.Water)
                    return 0.9f;
            }
        }
        // Si el objetivo esta junto al agua, el cocodrilo es util,
        // aunque en una zona terrestre el camello mantiene su especialidad.
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            GridNode n = gridManager.GetNode(target.gridX + dx, target.gridZ + dz);
            if (n != null && n.terrainType == TerrainType.Water) return 0.35f;
        }
        return 0f;
    }

    private float ScoreRecruit(AnimalUnit template, AnimalType type,
        bool needDefence, bool needEconomy, int sameTypeCount, float aquaticNeed)
    {
        // Puntuacion por rol, no fuerza/coste: dividir por coste provocaba
        // que se comprase casi siempre el jabali. El precio es una restriccion.
        float value;
        if (needDefence)
            value = template.defense * 3f + template.maxHealth * 0.6f +
                template.attack * 1.2f + template.attackRange;
        else if (needEconomy)
            value = template.movementPoints * 3f +
                8f / Mathf.Max(1f, template.desertMovementCost) +
                4f / Mathf.Max(1f, template.snowMovementCost) +
                template.maxHealth * 0.12f;
        else
            value = template.attack * 3.5f +
                template.movementPoints * 1.1f +
                template.attackRange * 1.5f + template.maxHealth * 0.1f;

        // Los roles diferencian especies y evitan armar un ejercito uniforme.
        if (needEconomy && type == AnimalType.Camello) value += 12f;
        if (needDefence && type == AnimalType.Gorila) value += 9f;
        if (!needEconomy && !needDefence && type == AnimalType.Tigre) value += 9f;
        // El cocodrilo no reemplaza al camello como recolector general:
        // es una opcion para atravesar agua, abrir una ruta o luchar junto a ella.
        // Si la economia requiere cruzar agua, la bonificacion es mayor.
        if (type == AnimalType.Cocodrilo)
            value += crocodileWaterBonus * aquaticNeed * (needEconomy ? 1.3f : 1f);
        value -= sameTypeCount * 3f; // Diversidad del ejercito.
        return value;
    }

    private bool TryRecruitGlobally()
    {
        if (!recruitAutomatically)
        {
            RecruitmentStatus = "Reclutamiento automatico desactivado";
            return false;
        }
        if (turnManager == null || turnManager.currentPlayerId != aiPlayerId ||
            turnManager.IsGameOver || resourceManager == null)
        {
            RecruitmentStatus = "Turno o recursos no validos";
            return false;
        }
        UnitSpawner spawner = turnManager.unitSpawner;
        if (spawner == null)
        {
            RecruitmentStatus = "Falta UnitSpawner";
            return false;
        }

        int availableFood = resourceManager.GetFood(aiPlayerId);
        bool needDefence = dangerCritical || dangerAlert;

        var counts = new System.Collections.Generic.Dictionary<AnimalType, int>();
        foreach (AnimalUnit animal in FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None))
        {
            if (!IsLivingUnit(animal)) continue;
            PlayerOwnership owner = animal.GetComponent<PlayerOwnership>();
            if (owner == null || owner.playerId != aiPlayerId) continue;
            counts[animal.animalType] = counts.TryGetValue(animal.animalType,
                out int count) ? count + 1 : 1;
        }

        counts.TryGetValue(AnimalType.Camello, out int camelsAlreadyOwned);
        // La escasez de ingresos es una necesidad estrategica independiente
        // del numero total de soldados. No necesitamos gastar por gastar.
        bool needEconomy = !needDefence &&
            friendlyCount >= minCombatUnitsBeforeCamel &&
            ownedResourceCount < desiredOccupiedResources &&
            camelsAlreadyOwned < desiredOccupiedResources;
        if (!NeedsReinforcements && !needEconomy)
        {
            RecruitmentStatus = "Ejercito y economia suficientes";
            return false;
        }

        float aquaticNeed = CalculateAquaticNeed(needDefence);
        var candidates = new System.Collections.Generic.List<RecruitCandidate>();
        foreach (AnimalType type in (AnimalType[])Enum.GetValues(typeof(AnimalType)))
        {
            GameObject prefab = GetRecruitPrefab(spawner, type);
            int cost = GetRecruitCost(spawner, type);
            if (prefab == null || cost < 0) continue;
            AnimalUnit animal = prefab.GetComponent<AnimalUnit>();
            if (animal == null || prefab.GetComponent<PlayerOwnership>() == null) continue;
            counts.TryGetValue(type, out int owned);
            candidates.Add(new RecruitCandidate
            {
                type = type, cost = cost, prefab = prefab,
                score = ScoreRecruit(animal, type, needDefence, needEconomy, owned, aquaticNeed)
            });
        }
        candidates.Sort((a, b) => {
            int comparison = b.score.CompareTo(a.score);
            if (comparison != 0) return comparison;
            comparison = a.cost.CompareTo(b.cost);
            return comparison != 0 ? comparison : a.type.CompareTo(b.type);
        });
        if (candidates.Count == 0)
        {
            RecruitmentStatus = "No hay prefabs validos";
            return false;
        }

        PlannedRecruitType = candidates[0].type;
        // Si faltan alimentos y el objetivo economico es un camello,
        // esperamos a reunir 10; no compramos jabali por ser el mas barato.
        // Una amenaza a la base permite gastar ya en un defensor viable.
        // Se informa a las IAs y a las herramientas de diagnostico de la
        // intencion economica. El acto de comprar sigue siendo EXCLUSIVO de
        // esta IA Global; ninguna IA individual debe repetirlo.
        int recruitPriority = Weighted(
            needDefence ? 125 : needEconomy ? 95 : 85,
            needDefence ? defenseWeight :
                needEconomy ? resourceWeight : expansionWeight);

        if (saveForPreferredRecruit && !needDefence && friendlyCount > 0 &&
            availableFood < candidates[0].cost)
        {
            SharedBlackboard.SetRecruitmentObjective(
                candidates[0].type, candidates[0].cost, true,
                recruitPriority, turnManager.turnNumber);
            RecruitmentStatus = "Ahorrando para " + candidates[0].type +
                " (" + availableFood + "/" + candidates[0].cost + ")";
            return false;
        }

        foreach (RecruitCandidate candidate in candidates)
        {
            if (candidate.cost > availableFood) continue;
            // UnitSpawner valida las casillas de aparicion, cuota y dinero.
            if (!spawner.CreateUnit(aiPlayerId, candidate.type)) continue;
            LastRecruitedType = candidate.type;
            SharedBlackboard.SetRecruitmentObjective(
                candidate.type, candidate.cost, false,
                recruitPriority, turnManager.turnNumber);
            food = resourceManager.GetFood(aiPlayerId);
            RecruitmentStatus = "Creado " + candidate.type +
                " por " + candidate.cost + " alimentos";
            Debug.Log("[IA GLOBAL][RECLUTAMIENTO] " + RecruitmentStatus);
            return true;
        }

        // Sin casilla libre/cuota o alimentos insuficientes: registramos que
        // se quiso comprar, en vez de fingir que el reclutamiento tuvo exito.
        bool lacksFood = availableFood < candidates[0].cost;
        SharedBlackboard.SetRecruitmentObjective(
            candidates[0].type, candidates[0].cost, lacksFood,
            recruitPriority, turnManager.turnNumber);
        RecruitmentStatus = "Sin compra viable (alimentos/casilla/cuota)";
        return false;
    }

    /// <summary>
    /// Compatibilidad con las IAs existentes. Las reservas oficiales a ejecutar
    /// son ahora las de la Blackboard, no una copia independiente.
    /// </summary>
    public bool IsHoldingResource(AnimalUnit unit)
    {
        return unit != null && SharedBlackboard != null &&
               SharedBlackboard.IsResourceCollectorReserved(unit);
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

        var optionalObjectives =
            new System.Collections.Generic.List<WeightedSelector.WeightedTask>();

        if (defencePriority > 0)
            optionalObjectives.Add(new WeightedSelector.WeightedTask(
                new PublishOptionalObjectiveTask(this,
                    Blackboard.ObjectiveTypes.IncreaseDefence,
                    defencePriority, threatPriority, attackPriority,
                    capturePriority, expansionPriority),
                Blackboard.ObjectiveTypes.IncreaseDefence));

        if (bestResourceNode != null)
            optionalObjectives.Add(new WeightedSelector.WeightedTask(
                new PublishOptionalObjectiveTask(this,
                    Blackboard.ObjectiveTypes.ControlArea,
                    defencePriority, threatPriority, attackPriority,
                    capturePriority, expansionPriority),
                Blackboard.ObjectiveTypes.ControlArea));

        if (NeedsReinforcements)
            optionalObjectives.Add(new WeightedSelector.WeightedTask(
                new PublishOptionalObjectiveTask(this,
                    Blackboard.ObjectiveTypes.ExpandInfluence,
                    defencePriority, threatPriority, attackPriority,
                    capturePriority, expansionPriority),
                Blackboard.ObjectiveTypes.ExpandInfluence));

        if (closestThreat != null && defencePriority > 0)
            optionalObjectives.Add(new WeightedSelector.WeightedTask(
                new PublishOptionalObjectiveTask(this,
                    Blackboard.ObjectiveTypes.FocusEnemyUnit,
                    defencePriority, threatPriority, attackPriority,
                    capturePriority, expansionPriority),
                Blackboard.ObjectiveTypes.FocusEnemyUnit));

        var weightedObjectives =
            new WeightedSelector(optionalObjectives.ToArray());
        weightedObjectives.BindBlackboard(SharedBlackboard);
        weightedObjectives.Run();
    }

    private void PublishOptionalObjective(
        Blackboard.ObjectiveTypes type,
        int defencePriority,
        int threatPriority,
        int attackPriority,
        int capturePriority,
        int expansionPriority)
    {
        int turn = turnManager.turnNumber;

        if (type == Blackboard.ObjectiveTypes.IncreaseDefence)
        {
            int finalDefence = Weighted(defencePriority, defenseWeight);
            if (dangerCritical) finalDefence = Mathf.Max(150, finalDefence);
            SharedBlackboard.SetObjective(type,
                finalDefence, 1, turn, targetTile: ownBase.CurrentNode,
                targetAreaRadius: baseAlertDistance, overrideExisting: true);
        }
        else if (type == Blackboard.ObjectiveTypes.FocusEnemyUnit &&
                 closestThreat != null)
        {
            SharedBlackboard.SetObjective(type,
                dangerCritical ? Mathf.Max(135, Weighted(threatPriority, defenseWeight))
                               : Weighted(threatPriority, defenseWeight),
                1, turn, targetUnit: closestThreat,
                overrideExisting: true);
        }
        else if (type == Blackboard.ObjectiveTypes.ControlArea &&
                 bestResourceNode != null)
        {
            int priority = food < lowFoodThreshold
                ? Mathf.Min(90, capturePriority + 25) : capturePriority;
            priority = Weighted(priority, resourceWeight);
            if (dangerCritical) priority = Mathf.Min(priority, 100);
            SharedBlackboard.SetObjective(type,
                priority, 1, turn, targetTile: bestResourceNode,
                overrideExisting: true);
        }
        else if (type == Blackboard.ObjectiveTypes.ExpandInfluence &&
                 NeedsReinforcements)
        {
            int priority = friendlyCount == 0 ? 110 :
                (CanAffordRecruitment ? Mathf.Max(expansionPriority, 85) : expansionPriority);
            priority = Weighted(priority, expansionWeight);
            if (dangerCritical) priority = Mathf.Min(priority, 120);
            SharedBlackboard.SetObjective(type,
                priority, 1, turn, targetTile: ownBase.CurrentNode,
                overrideExisting: true);
        }
    }

    // Tarea independiente del arbol: tras evaluar seguridad y economia,
    // registra TODAS las unidades que deben permanecer recolectando.
    private void PublishResourceRetentionOrders()
    {
        if (SharedBlackboard == null || holdOrders.Count == 0) return;

        foreach (ResourceHoldOrder order in holdOrders)
            SharedBlackboard.AddResourceHoldOrder(
                order.assignedUnit, order.targetNode, order.priority);

        // La entrada general sirve para explicar y depurar esta decision;
        // la lista de la Blackboard identifica CADA unidad reservada.
        ResourceHoldOrder collector = holdOrders[0];
        SharedBlackboard.SetObjective(Blackboard.ObjectiveTypes.MaintainResource,
            collector.priority, 1, turnManager.turnNumber,
            targetTile: collector.targetNode,
            targetUnit: collector.assignedUnit,
            overrideExisting: true);

        // Compatibilidad con el objetivo defensivo antiguo. No expresa
        // por si mismo que el animal deba quedarse quieto; para ello la IA
        // individual tendra que consultar IsResourceCollectorReserved().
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

    private sealed class PublishOptionalObjectiveTask : BehaviourTask
    {
        private readonly GlobalAIController ai;
        private readonly Blackboard.ObjectiveTypes type;
        private readonly int defencePriority;
        private readonly int threatPriority;
        private readonly int attackPriority;
        private readonly int capturePriority;
        private readonly int expansionPriority;

        public PublishOptionalObjectiveTask(
            GlobalAIController ai,
            Blackboard.ObjectiveTypes type,
            int defencePriority,
            int threatPriority,
            int attackPriority,
            int capturePriority,
            int expansionPriority)
        {
            this.ai = ai;
            this.type = type;
            this.defencePriority = defencePriority;
            this.threatPriority = threatPriority;
            this.attackPriority = attackPriority;
            this.capturePriority = capturePriority;
            this.expansionPriority = expansionPriority;
        }

        public override TerminationType Run()
        {
            ai.PublishOptionalObjective(
                type,
                defencePriority,
                threatPriority,
                attackPriority,
                capturePriority,
                expansionPriority);
            return TerminationType.SUCCESS;
        }
    }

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
    private sealed class RecruitGlobalUnitTask : BehaviourTask
    {
        private readonly GlobalAIController ai;
        public RecruitGlobalUnitTask(GlobalAIController ai) { this.ai = ai; }
        public override TerminationType Run()
        {
            ai.TryRecruitGlobally();
            return TerminationType.SUCCESS;
        }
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
