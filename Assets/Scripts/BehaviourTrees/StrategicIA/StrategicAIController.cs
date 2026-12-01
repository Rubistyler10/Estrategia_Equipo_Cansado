using System.Collections;
using UnityEngine;

public sealed class StrategicAIController : PlayerTurnAgent
{
    [SerializeField] private GlobalAIController globalAI;
    [Header("Ritmo de la IA")]
    [SerializeField, Min(0f)] private float pauseBeforeMoveSeconds = 0f;
    [SerializeField, Min(0f)] private float pauseAfterMoveSeconds = 0f;

    [SerializeField] private bool waitForTurnBanner = false;

    private bool playing;

    public override void PlayTurn(TurnManager turnManager)
    {
        if (playing || turnManager == null || turnManager.IsGameOver) return;
        playing = true;
        StartCoroutine(ExecuteTurn(turnManager, turnManager.currentPlayerId, turnManager.turnNumber));
    }

    private IEnumerator ExecuteTurn(TurnManager turns, int playerId, int turnNumber)
    {
        // Permitir que Start() registre las unidades si la IA empieza la partida.
        yield return null;
        try
        {
            if (!StillActive(turns, playerId, turnNumber)) yield break;
            WWTurnBanner turnBanner =
                FindFirstObjectByType<WWTurnBanner>();
            if (waitForTurnBanner && turnBanner != null && turnBanner.isActiveAndEnabled)
                yield return turnBanner.EsperarFinBanner(playerId);

            if (!StillActive(turns, playerId, turnNumber)) yield break;
            if (globalAI == null) globalAI = FindFirstObjectByType<GlobalAIController>();
            if (globalAI == null || globalAI.aiPlayerId != playerId || globalAI.SharedBlackboard == null)
            {
                Debug.LogError("[IA ESTRATEGICA] Falta GlobalAIController compatible con el jugador activo. Se cede el turno.");
                yield break;
            }
            globalAI.EvaluateNow();
            Debug.Log("[IA ESTRATEGICA] Inicio de decisiones del turno.");
            var context = new StrategicAIContext(turns, globalAI, playerId);
            BehaviourTask readOrders = new ReadStrategicOrdersTask(context);
            readOrders.BindBlackboard(globalAI.SharedBlackboard);
            if (readOrders.Run() != BehaviourTask.TerminationType.SUCCESS ||
                !context.IsActive)
                yield break;

            var selectAction = new SelectStrategicActionTask(context);
            selectAction.BindBlackboard(globalAI.SharedBlackboard);
            CombatSystem combatSystem =
                FindFirstObjectByType<CombatSystem>();
            bool waitedBeforeFirstMove = false;

            while (StillActive(turns, playerId, turnNumber))
            {
                if (selectAction.Run() !=
                    BehaviourTask.TerminationType.SUCCESS)
                    break;

                AnimalUnit unit = context.SelectedUnit;
                context.UsedUnits.Add(unit);
                context.CompletedObjectives.Add(context.SelectedObjective);

                if (unit == null || context.Destination == null ||
                    context.TacticalPath == null)
                    continue;

                bool actionPerformed = TryAttackTarget(
                    unit, context, combatSystem);

                if (actionPerformed)
                {
                    while (unit != null && unit.IsMoving &&
                           StillActive(turns, playerId, turnNumber))
                        yield return null;
                }

                if (!actionPerformed && context.TacticalPath.Count > 1)
                {
                    if (!waitedBeforeFirstMove &&
                        pauseBeforeMoveSeconds > 0f)
                    {
                        yield return new WaitForSeconds(pauseBeforeMoveSeconds);
                    }
                    waitedBeforeFirstMove = true;

                    if (!StillActive(turns, playerId, turnNumber))
                        yield break;

                    if (unit.MoveAlongPath(context.TacticalPath))
                    {
                        while (unit != null && unit.IsMoving &&
                               StillActive(turns, playerId, turnNumber))
                            yield return null;

                        if (unit != null &&
                            StillActive(turns, playerId, turnNumber))
                        {
                            Debug.Log(
                                $"[IA ESTRATEGICA][MOVIMIENTO COMPLETADO] " +
                                $"{context.SelectedObjective}: {unit.name} " +
                                $"en ({unit.CurrentNode.gridX}, " +
                                $"{unit.CurrentNode.gridZ}) usando Dijkstra.");
                            actionPerformed = true;
                            if (TryAttackTarget(
                                unit, context, combatSystem))
                            {
                                while (unit != null && unit.IsMoving &&
                                       StillActive(turns, playerId, turnNumber))
                                    yield return null;
                            }
                        }
                    }
                    else
                        Debug.LogWarning(
                            "[IA ESTRATEGICA] El movimiento fue rechazado " +
                            "por AnimalUnit.");
                }

                if (actionPerformed && pauseAfterMoveSeconds > 0f &&
                    StillActive(turns, playerId, turnNumber))
                    yield return new WaitForSeconds(pauseAfterMoveSeconds);

                if (!actionPerformed &&
                    (context.TargetUnit != null || context.TargetBase != null) &&
                    combatSystem == null)
                {
                    Debug.LogError(
                        "[IA ESTRATEGICA] No hay CombatSystem; no se puede " +
                        "ejecutar el objetivo de ataque.");
                }
            }
        }
        finally
        {
            playing = false;
            if (StillActive(turns, playerId, turnNumber))
            {
                Debug.Log("[IA ESTRATEGICA][FIN TURNO]");
                turns.EndTurn();
            }
        }
    }

    private static bool StillActive(TurnManager turns, int playerId, int turnNumber)
        => turns != null && !turns.IsGameOver && turns.IsPlayersTurn(playerId) && turns.turnNumber == turnNumber;

    private static bool TryAttackTarget(
        AnimalUnit attacker, StrategicAIContext context,
        CombatSystem combatSystem)
    {
        if (attacker == null || !attacker.CanAttack() ||
            combatSystem == null)
            return false;

        if (context.TargetUnit != null &&
            IsWithinRange(attacker, context.TargetUnit.CurrentNode))
            return combatSystem.TryAttack(attacker, context.TargetUnit);

        if (context.TargetBase != null &&
            IsWithinRange(attacker, context.TargetBase.CurrentNode))
            return combatSystem.TryAttack(attacker, context.TargetBase);

        return false;
    }

    private static bool IsWithinRange(AnimalUnit unit, GridNode target)
    {
        if (unit.CurrentNode == null || target == null)
            return false;

        return Mathf.Max(
            Mathf.Abs(unit.CurrentNode.gridX - target.gridX),
            Mathf.Abs(unit.CurrentNode.gridZ - target.gridZ)
        ) <= unit.attackRange;
    }
}
