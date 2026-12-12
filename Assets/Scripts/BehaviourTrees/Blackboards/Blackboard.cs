using System.Collections.Generic;
using UnityEngine;

public class Blackboard
{
    InfluenceMap influenceMap;
    int playerId;
    private readonly Dictionary<ObjectiveTypes, float> objectiveWeights =
        new Dictionary<ObjectiveTypes, float>();
    public enum ObjectiveTypes
    {
        IncreaseAggression,
        DecreaseAggression,
        IncreaseDefence,
        ControlArea,
        FocusTile,
        FocusEnemyUnit,
        ExpandInfluence,
        DefendAllyUnit,

        // Nuevos tipos de IA Global. Se añaden AL FINAL para conservar
        // los valores anteriores del enum y no afectar a las IAs individuales.
        MaintainResource,
        RecruitUnit,
        SaveForRecruitment,
    }

    public struct ObjectiveData
    {
        public int priority {get; private set;}
        public int turnsToExpiration {get; private set;}
        public int turnOfCreation {get; private set;}
        public GridNode targetTile {get; private set;}
        public int targetAreaRadius {get; private set;}
        public AnimalUnit targetUnit {get; private set;}
        // Opcionales para reclutamiento. Los objetivos antiguos no los necesitan.
        public AnimalType? recruitType {get; private set;}
        public int requiredFood {get; private set;}

        public ObjectiveData(
            int priority,
            int turnsToExpiration,
            int turnOfCreation,
            GridNode targetTile = null,
            int targetAreaRadius = 0,
            AnimalUnit targetUnit = null,
            AnimalType? recruitType = null,
            int requiredFood = 0
        )
        {
            this.priority = priority;
            this.turnsToExpiration = turnsToExpiration;
            this.turnOfCreation = turnOfCreation;
            this.targetTile = targetTile;
            this.targetAreaRadius = targetAreaRadius;
            this.targetUnit = targetUnit;
            this.recruitType = recruitType;
            this.requiredFood = requiredFood;
        }
    }

    // Reservas de recolectores. No reemplazan los objetivos generales del
    // diccionario: permiten mantener varias unidades sobre distintos recursos.
    public struct ResourceHoldData
    {
        public AnimalUnit unit { get; private set; }
        public GridNode node { get; private set; }
        public int priority { get; private set; }

        public ResourceHoldData(AnimalUnit unit, GridNode node, int priority)
        {
            this.unit = unit;
            this.node = node;
            this.priority = priority;
        }
    }

    private readonly List<ResourceHoldData> resourceHoldOrders =
        new List<ResourceHoldData>();

    public void AddResourceHoldOrder(AnimalUnit unit, GridNode node, int priority)
    {
        if (unit == null || node == null) return;

        // Cada animal puede tener una sola orden de permanencia activa.
        for (int i = 0; i < resourceHoldOrders.Count; i++)
        {
            if (resourceHoldOrders[i].unit != unit) continue;
            resourceHoldOrders[i] = new ResourceHoldData(unit, node, priority);
            return;
        }

        resourceHoldOrders.Add(new ResourceHoldData(unit, node, priority));
    }

    // Util para las IAs individuales: saber que casilla debe mantener esta unidad.
    public bool TryGetResourceHoldOrder(AnimalUnit unit, out ResourceHoldData order)
    {
        foreach (var item in resourceHoldOrders)
        {
            if (item.unit != unit) continue;
            order = item;
            return true;
        }
        order = default;
        return false;
    }

    public void RemoveResourceHoldOrder(AnimalUnit unit)
    {
        resourceHoldOrders.RemoveAll(item => item.unit == unit);
    }

    public bool IsResourceCollectorReserved(AnimalUnit unit)
    {
        if (unit == null) return false;
        foreach (var order in resourceHoldOrders)
            if (order.unit == unit) return true;
        return false;
    }

    public List<ResourceHoldData> GetResourceHoldOrders()
    {
        // Copia para evitar modificaciones externas de la Blackboard.
        return new List<ResourceHoldData>(resourceHoldOrders);
    }

    public void ClearResourceHoldOrders()
    {
        resourceHoldOrders.Clear();
    }

    public void SetObjectiveWeight(ObjectiveTypes type, float weight)
    {
        objectiveWeights[type] = Mathf.Max(0f, weight);
    }

    public float GetObjectiveWeight(ObjectiveTypes type)
    {
        return objectiveWeights.TryGetValue(type, out float weight) ? weight : 1f;
    }

    Dictionary<ObjectiveTypes, ObjectiveData> objectives;

    public Blackboard(InfluenceMap influenceMap, int playerId)
    {
        this.influenceMap = influenceMap;
        this.playerId = playerId;
        objectives = new();
    }

    /// <summary>
    /// Adds an objective to the blackboard or updates an existing one. 
    /// If an objective of the same type already exists, 
    /// it will be replaced if the new objective has a higher priority
    /// or if overrideExisting is set to true.
    /// </summary>
    public void SetObjective(
        ObjectiveTypes type,
        int priority,
        int turnsToExpiration,
        int turnOfCreation,
        GridNode targetTile = null,
        int targetAreaRadius = 0,
        AnimalUnit targetUnit = null,
        bool overrideExisting = false,
        AnimalType? recruitType = null,
        int requiredFood = 0
    )
    {
        if (objectives.ContainsKey(type) && !overrideExisting && (priority <= objectives[type].priority))
        {
            Debug.LogWarning($"Objective of type {type} already exists and overrideExisting is false. Objective not added.");
            return;
        }

        objectives[type] = new ObjectiveData(
            priority,
            turnsToExpiration,
            turnOfCreation,
            targetTile,
            targetAreaRadius,
            targetUnit,
            recruitType,
            requiredFood
        );
    }

    /// <summary>
    /// Guarda una intencion ECONOMICA de la IA Global (comprar o ahorrar para un
    /// animal concreto). NO crea unidades: la IA Global ya usa UnitSpawner.
    /// Los arboles individuales pueden ignorar estos objetivos sin problema.
    /// </summary>
    public void SetRecruitmentObjective(AnimalType animalType, int cost,
        bool saving, int priority, int currentTurn)
    {
        // No tener dos decisiones de compra contradictorias en el mismo turno.
        objectives.Remove(ObjectiveTypes.RecruitUnit);
        objectives.Remove(ObjectiveTypes.SaveForRecruitment);

        SetObjective(
            saving ? ObjectiveTypes.SaveForRecruitment : ObjectiveTypes.RecruitUnit,
            priority, 1, currentTurn, overrideExisting: true,
            recruitType: animalType, requiredFood: cost);
    }

    /// <summary>
    /// Removes an objective from the blackboard. If the objective does not exist, a warning is logged.
    /// </summary>
    public void RemoveObjective(ObjectiveTypes type)
    {
        if (objectives.ContainsKey(type))
        {
            objectives.Remove(type);
        }
        else
        {
            Debug.LogWarning($"Objective of type {type} does not exist. Cannot remove.");
        }
    }

    public void RemoveExpiredObjectives(int currentTurn)
    {
        List<ObjectiveTypes> objectivesToRemove = new List<ObjectiveTypes>();

        foreach (var kvp in objectives)
        {
            ObjectiveData data = kvp.Value;
            if (currentTurn - data.turnOfCreation >= data.turnsToExpiration)
            {
                objectivesToRemove.Add(kvp.Key);
            }
        }

        foreach (var type in objectivesToRemove)
        {
            objectives.Remove(type);
        }
    }

    public void ClearObjectives()
    {
        objectives.Clear();
        // Todas las ordenes (incluidas las reservas) se regeneran al evaluar
        // el turno. La IA no conserva ordenes antiguas por accidente.
        ClearResourceHoldOrders();
    }
    
    public ObjectiveData? GetObjective(ObjectiveTypes type)
    {
        if (objectives.TryGetValue(type, out ObjectiveData data))
        {
            return data;
        }
        return null;
    }
    public ObjectiveData? GetHighestPriorityObjective()
    {
        ObjectiveData? highestPriorityObjective = null;

        foreach (var kvp in objectives)
        {
            if (highestPriorityObjective == null || kvp.Value.priority > highestPriorityObjective.Value.priority)
            {
                highestPriorityObjective = kvp.Value;
            }
        }

        return highestPriorityObjective;
    }

    public Dictionary<ObjectiveTypes, ObjectiveData> GetAllObjectives()
    {
        return new Dictionary<ObjectiveTypes, ObjectiveData>(objectives);
    }

}