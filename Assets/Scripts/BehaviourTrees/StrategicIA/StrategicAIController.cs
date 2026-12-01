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
            BehaviourTask root = new Sequencer(
                new ReadStrategicOrdersTask(context),
                new Selector(new SelectResourceCollectorTask(context), new NoStrategicActionTask()));
            root.BindBlackboard(globalAI.SharedBlackboard);

            if (root.Run() != BehaviourTask.TerminationType.SUCCESS || !context.IsActive)
                yield break;
            AnimalUnit unit = context.SelectedUnit;
            if (unit != null && context.Destination != null &&
                context.TacticalPath != null)
            {
                if (pauseBeforeMoveSeconds > 0f)
                    yield return new WaitForSeconds(pauseBeforeMoveSeconds);

                if (!StillActive(turns, playerId, turnNumber))
                    yield break;

                if (unit.MoveAlongPath(context.TacticalPath))
                {
                    while (unit != null && unit.IsMoving && StillActive(turns, playerId, turnNumber))
                        yield return null;
                    if (unit != null && StillActive(turns, playerId, turnNumber))
                    {
                        Debug.Log(
                            $"[IA ESTRATEGICA][MOVIMIENTO COMPLETADO] " +
                            $"{unit.name} en ({unit.CurrentNode.gridX}, " +
                            $"{unit.CurrentNode.gridZ}) usando Dijkstra táctico.");
                        if (pauseAfterMoveSeconds > 0f)
                            yield return new WaitForSeconds(
                                pauseAfterMoveSeconds);
                    }
                }
                else Debug.LogWarning("[IA ESTRATEGICA] El movimiento fue rechazado por AnimalUnit.");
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
}
