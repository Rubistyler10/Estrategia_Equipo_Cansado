using System.Collections;
using UnityEngine;

public sealed class StrategicAIController : PlayerTurnAgent
{
    [SerializeField] private GlobalAIController globalAI;
    [Header("Ritmo de la IA")]
    [SerializeField, Min(0f)] private float pauseBeforeMoveSeconds = 1f;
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
            // Single evaluation per AI turn; Global automatic evaluation should be off in Inspector.
            globalAI.EvaluateNow();
            var context = new StrategicAIContext(turns, globalAI, playerId);
            BehaviourTask prepare = new ReadStrategicOrdersTask(context);
            prepare.BindBlackboard(globalAI.SharedBlackboard);
            if (prepare.Run() != BehaviourTask.TerminationType.SUCCESS) yield break;
            BehaviourTask root = new Selector(new SelectNextStrategicActionTask(context), new NoStrategicActionTask());
            root.BindBlackboard(globalAI.SharedBlackboard);
            CombatSystem combat = FindFirstObjectByType<CombatSystem>();
            bool recruitmentHandled = false;
            while (StillActive(turns, playerId, turnNumber))
            {
                if (root.Run() != BehaviourTask.TerminationType.SUCCESS) break;
                AnimalUnit unit = context.SelectedUnit;
                if (unit == null || context.TacticalPath == null)
                {
                    // Recruitment is a synchronous leaf without a movement selection.
                    if (context.Recruited && !recruitmentHandled)
                    {
                        recruitmentHandled = true;
                        yield return null;
                        continue;
                    }
                    break;
                }
                context.Assigned.Add(unit);
                if (context.TacticalPath.Count > 1)
                {
                    if (pauseBeforeMoveSeconds > 0f) yield return new WaitForSeconds(pauseBeforeMoveSeconds);
                    if (!StillActive(turns, playerId, turnNumber)) yield break;
                    if (unit == null || !turns.CanUnitAct(unit) || !unit.MoveAlongPath(context.TacticalPath))
                    {
                        Debug.LogWarning("[IA ESTRATEGICA] Movimiento rechazado; se prueba el siguiente objetivo.");
                        continue;
                    }
                    while (unit != null && unit.IsMoving && StillActive(turns, playerId, turnNumber)) yield return null;
                    if (unit != null && unit.CurrentNode != null)
                        Debug.Log($"[IA ESTRATEGICA][MOVIMIENTO COMPLETADO] {unit.name} en ({unit.CurrentNode.gridX}, {unit.CurrentNode.gridZ}) usando Dijkstra tactico.");
                }
                if (!StillActive(turns, playerId, turnNumber)) yield break;
                if (combat != null && unit != null && turns.CanUnitAct(unit) && unit.CanAttack() && unit.CurrentNode != null)
                {
                    var enemy = context.EnemyTarget;
                    var enemyBase = context.BaseTarget;
                    bool attacked = false;
                    if (enemy != null && !enemy.IsDead && enemy.CurrentHealth > 0 && enemy.CurrentNode != null &&
                        SelectCombatObjectiveTask.Distance(unit.CurrentNode, enemy.CurrentNode) <= unit.attackRange)
                        attacked = combat.TryAttack(unit, enemy);
                    else if (enemyBase != null && !enemyBase.IsDestroyed && enemyBase.CurrentNode != null &&
                        SelectCombatObjectiveTask.Distance(unit.CurrentNode, enemyBase.CurrentNode) <= unit.attackRange)
                        attacked = combat.TryAttack(unit, enemyBase);
                    if (attacked) Debug.Log($"[IA ESTRATEGICA][ATAQUE] {unit.name}");
                    while (unit != null && unit.IsMoving && StillActive(turns, playerId, turnNumber)) yield return null;
                }
                if (pauseAfterMoveSeconds > 0f && StillActive(turns, playerId, turnNumber))
                    yield return new WaitForSeconds(pauseAfterMoveSeconds);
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
