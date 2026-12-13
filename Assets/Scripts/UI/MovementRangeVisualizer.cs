using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Previsualiza el movimiento sin cambiar las reglas de AnimalUnit.
/// Azul = jugador 1; rojo = jugador 2.
/// Durante el arrastre, el alcance sigue anclado a CurrentNode (origen real)
/// y una marca adicional sigue al cursor para indicar el destino propuesto.
/// </summary>
public class MovementRangeVisualizer : MonoBehaviour
{
    [Header("Referencias")]
    public Camera gameCamera;
    public GridManager gridManager;
    public AnimalDragController dragController;

    [Header("Sprites de alcance de Nerea")]
    public Sprite casillaMovimientoAzul;
    public Sprite casillaMovimientoRoja;
    public Sprite casillaMovimientoCompartida;

    [Header("Sprites de destino durante el arrastre")]
    public Sprite casillaDestinoValido;   // WW_Casilla_Cursor_SI
    public Sprite casillaDestinoInvalido; // WW_Casilla_Cursor_No
    public Sprite casillaPrevisualizacion; // Respaldo para ataque valido (marco dorado)

    [Header("Posicion de las casillas")]
    [Range(0.6f, 1f)] public float cellFill = 0.94f;
    public float heightAboveNode = 1.03f;
    [Range(0.1f, 1f)] public float movementOpacity = 0.65f;

    [Header("Ataque (si se usa el marco dorado)")]
    public Color attackDestinationColor = new Color(1f, 0.85f, 0.35f, 1f);

    private readonly List<SpriteRenderer> pooledCells = new List<SpriteRenderer>();
    private readonly HashSet<GridNode> reachableNodes = new HashSet<GridNode>();
    private SpriteRenderer previewCell;
    private int visibleCells;

    private AnimalUnit shownUnit;
    private GridNode shownOrigin;
    private int shownPlayerId = -1;
    private int shownMovementPoints = -1;
    private bool shownMovementAllowed;
    private int shownBoardSignature;
    private float nextBoardCheck;

    private void Awake()
    {
        if (gameCamera == null)
            gameCamera = Camera.main;

        if (gridManager == null)
            gridManager = FindFirstObjectByType<GridManager>();

        if (dragController == null)
            dragController = FindFirstObjectByType<AnimalDragController>();

        previewCell = CreateVisual("DestinoDuranteArrastre", 25);
        previewCell.enabled = false;
    }

    private void LateUpdate()
    {
        if (DijkstraPathfinding.SuppressOtherDebugGizmos ||
            InfluenceMap.SuppressOtherDebugGizmos)
        {
            HideAll();
            return;
        }

        if (gameCamera == null || gridManager == null ||
            gridManager.Grid == null || gridManager.ground == null)
        {
            HideAll();
            return;
        }

        AnimalUnit draggedUnit = dragController != null
            ? dragController.SelectedAnimal : null;
        bool isDragging = draggedUnit != null;

        // El arrastre tiene preferencia: el modelo puede estar ya bajo el raton
        // en otra casilla, pero su origen valido continua siendo CurrentNode.
        AnimalUnit unit = isDragging ? draggedUnit : GetHoveredUnit();
        if (unit == null || !unit.isActiveAndEnabled ||
            unit.CurrentNode == null || unit.IsDead)
        {
            HideAll();
            return;
        }

        PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
        if (owner == null)
        {
            HideAll();
            return;
        }

        bool canShowMovement = !isDragging || unit.CanMove();
        bool boardChanged = false;
        if (Time.unscaledTime >= nextBoardCheck)
        {
            nextBoardCheck = Time.unscaledTime + 0.2f;
            int signature = GetBoardSignature();
            boardChanged = signature != shownBoardSignature;
            shownBoardSignature = signature;
        }
        if (shownUnit != unit || shownOrigin != unit.CurrentNode ||
            shownPlayerId != owner.playerId ||
            shownMovementPoints != unit.movementPoints ||
            shownMovementAllowed != canShowMovement || boardChanged)
        {
            RebuildRange(unit, owner.playerId, canShowMovement);
        }

        if (isDragging)
            UpdateDragPreview(unit);
        else
            previewCell.enabled = false;
    }

    private void RebuildRange(AnimalUnit unit, int playerId, bool canShowMovement)
    {
        HideRange();
        reachableNodes.Clear();

        shownUnit = unit;
        shownOrigin = unit.CurrentNode;
        shownPlayerId = playerId;
        shownMovementPoints = unit.movementPoints;
        shownMovementAllowed = canShowMovement;

        if (!canShowMovement)
            return;

        Sprite sprite = playerId == 1
            ? casillaMovimientoAzul : casillaMovimientoRoja;

        if (sprite == null)
        {
            Debug.LogWarning("MovementRangeVisualizer: falta asignar el sprite de movimiento del jugador " + playerId);
            return;
        }

        // Como el coste minimo de cada paso es 1, ningun destino puede
        // estar a mas de movementPoints casillas de distancia (8 direcciones).
        // Dijkstra calcula el alcance de cada unidad en una sola búsqueda.
        HashSet<GridNode> movementReachableNodes =
            unit.pathfinding != null
                ? unit.pathfinding.FindReachableNodes(
                    unit.CurrentNode, unit, unit.movementPoints)
                : new HashSet<GridNode>();
        List<AnimalUnit> enemies = new List<AnimalUnit>();
        Dictionary<AnimalUnit, HashSet<GridNode>> enemyReachableNodes =
            new Dictionary<AnimalUnit, HashSet<GridNode>>();
        if (casillaMovimientoCompartida != null)
        {
            foreach (AnimalUnit other in FindObjectsByType<AnimalUnit>(FindObjectsSortMode.None))
            {
                if (other == null || !other.isActiveAndEnabled || other.IsDead ||
                    other.CurrentNode == null || other.movementPoints <= 0 ||
                    other.pathfinding == null)
                    continue;
                PlayerOwnership otherOwner = other.GetComponent<PlayerOwnership>();
                if (otherOwner != null && otherOwner.playerId != playerId)
                {
                    enemies.Add(other);
                    enemyReachableNodes.Add(
                        other,
                        other.pathfinding.FindReachableNodes(
                            other.CurrentNode, other, other.movementPoints));
                }
            }
        }

        GridNode origin = unit.CurrentNode;
        int radius = Mathf.Max(0, unit.movementPoints);
        int minX = Mathf.Max(0, origin.gridX - radius);
        int maxX = Mathf.Min(gridManager.width - 1, origin.gridX + radius);
        int minZ = Mathf.Max(0, origin.gridZ - radius);
        int maxZ = Mathf.Min(gridManager.depth - 1, origin.gridZ + radius);

        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                GridNode node = gridManager.GetNode(x, z);
                if (node == null || node == origin ||
                    !node.isWalkable || node.isOccupied)
                    continue;

                if (!movementReachableNodes.Contains(node))
                    continue;

                reachableNodes.Add(node);
                SpriteRenderer cell = GetPooledCell(visibleCells++);
                Sprite cellSprite = sprite;
                foreach (AnimalUnit enemy in enemies)
                {
                    int dx = Mathf.Abs(enemy.CurrentNode.gridX - node.gridX);
                    int dz = Mathf.Abs(enemy.CurrentNode.gridZ - node.gridZ);
                    if (Mathf.Max(dx, dz) > enemy.movementPoints)
                        continue;
                    // Alcance potencial en su propio turno, no permiso de mover ahora.
                    if (enemyReachableNodes[enemy].Contains(node))
                    {
                        cellSprite = casillaMovimientoCompartida;
                        break;
                    }
                }
                PlaceCell(cell, node, cellSprite, movementOpacity, heightAboveNode);
            }
        }
    }

    // Detecta cambios de ocupacion, terreno y unidades sin recalcular rutas cada frame.
    private int GetBoardSignature()
    {
        unchecked
        {
            int hash = 17;
            foreach (GridNode node in gridManager.Grid)
            {
                if (node == null) continue;
                hash = hash * 31 + (node.isWalkable ? 1 : 0);
                hash = hash * 31 + (int)node.terrainType;
                hash = hash * 31 + (node.isOccupied ? 1 : 0);
                hash = hash * 31 + (node.occupant != null ? node.occupant.GetInstanceID() : 0);
            }
            foreach (AnimalUnit unit in FindObjectsByType<AnimalUnit>(FindObjectsSortMode.InstanceID))
            {
                if (unit == null || !unit.isActiveAndEnabled || unit.IsDead || unit.CurrentNode == null)
                    continue;
                PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
                hash = hash * 31 + unit.GetInstanceID();
                hash = hash * 31 + unit.CurrentNode.gridX;
                hash = hash * 31 + unit.CurrentNode.gridZ;
                hash = hash * 31 + unit.movementPoints;
                hash = hash * 31 + (owner != null ? owner.playerId : 0);
            }
            return hash;
        }
    }

    private void UpdateDragPreview(AnimalUnit unit)
    {
        if (IsOverUI() ||
            !TryGetBoardNode(out GridNode target) ||
            target == unit.CurrentNode)
        {
            previewCell.enabled = false;
            return;
        }

        // El sprite ya trae sus colores: no lo teñimos de verde/rojo.
        // Un obstaculo o una casilla ocupada no atacable se marcan con X.
        bool movimientoValido = unit.CanMove() &&
                                target.isWalkable &&
                                reachableNodes.Contains(target);
        bool ataqueValido = !movimientoValido && CanAttackTarget(unit, target);

        Sprite sprite;
        Color color = Color.white;

        if (movimientoValido)
        {
            sprite = casillaDestinoValido;
        }
        else if (ataqueValido)
        {
            // Conservamos una indicacion distinta para atacar.
            // Si falta este sprite, usamos el verde para no ocultar el objetivo.
            sprite = casillaPrevisualizacion != null
                ? casillaPrevisualizacion : casillaDestinoValido;
            if (casillaPrevisualizacion != null)
                color = attackDestinationColor;
        }
        else
        {
            sprite = casillaDestinoInvalido;
        }

        PlaceCell(previewCell, target, sprite, color.a,
            heightAboveNode + 0.04f);
        previewCell.color = color;
    }

    private bool CanAttackTarget(AnimalUnit attacker, GridNode target)
    {
        if (!attacker.CanAttack() || target == null ||
            !target.isOccupied || target.occupant == null)
            return false;

        PlayerOwnership attackerOwner = attacker.GetComponent<PlayerOwnership>();
        if (attackerOwner == null)
            return false;

        AnimalUnit otherUnit = target.occupant.GetComponent<AnimalUnit>();
        PlayerBase otherBase = target.occupant.GetComponent<PlayerBase>();

        int otherPlayer;
        if (otherUnit != null)
        {
            PlayerOwnership targetOwner = otherUnit.GetComponent<PlayerOwnership>();
            if (targetOwner == null || otherUnit.IsDead)
                return false;
            otherPlayer = targetOwner.playerId;
        }
        else if (otherBase != null && !otherBase.IsDestroyed)
        {
            otherPlayer = otherBase.playerId;
        }
        else
        {
            return false;
        }

        int dx = Mathf.Abs(attacker.CurrentNode.gridX - target.gridX);
        int dz = Mathf.Abs(attacker.CurrentNode.gridZ - target.gridZ);
        return otherPlayer != attackerOwner.playerId &&
               Mathf.Max(dx, dz) <= attacker.attackRange;
    }

    private AnimalUnit GetHoveredUnit()
    {
        if (IsOverUI())
            return null;

        Vector2 pointer = MousePosition();
        if (!IsOnScreen(pointer))
            return null;

        Ray ray = gameCamera.ScreenPointToRay(pointer);
        if (!Physics.Raycast(ray, out RaycastHit hit, 1000f,
                ~0, QueryTriggerInteraction.Ignore))
            return null;

        return hit.collider.GetComponentInParent<AnimalUnit>();
    }

    private bool TryGetBoardNode(out GridNode node)
    {
        node = null;
        Vector2 pointer = MousePosition();
        if (!IsOnScreen(pointer))
            return false;

        Ray ray = gameCamera.ScreenPointToRay(pointer);
        Plane boardPlane = new Plane(Vector3.up, gridManager.ground.position);
        if (!boardPlane.Raycast(ray, out float distance))
            return false;

        Vector3 point = ray.GetPoint(distance);
        Vector3 center = gridManager.ground.position;
        float halfX = gridManager.width * gridManager.cellSize / 2f;
        float halfZ = gridManager.depth * gridManager.cellSize / 2f;

        if (point.x < center.x - halfX || point.x >= center.x + halfX ||
            point.z < center.z - halfZ || point.z >= center.z + halfZ)
            return false;

        node = gridManager.GetNodeFromWorldPosition(point);
        return node != null;
    }

    private SpriteRenderer GetPooledCell(int index)
    {
        while (pooledCells.Count <= index)
            pooledCells.Add(CreateVisual("CasillaAlcanzable_" + pooledCells.Count, 10));
        return pooledCells[index];
    }

    private SpriteRenderer CreateVisual(string visualName, int sortingOrder)
    {
        GameObject child = new GameObject(visualName);
        child.transform.SetParent(transform, false);
        child.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

        SpriteRenderer renderer = child.AddComponent<SpriteRenderer>();
        renderer.sortingOrder = sortingOrder;
        renderer.enabled = false;
        // Sin Collider: no bloquea raycasts, seleccion ni el sistema de terrenos.
        return renderer;
    }

    private void PlaceCell(SpriteRenderer cell, GridNode node,
        Sprite sprite, float opacity, float yOffset)
    {
        if (sprite == null)
        {
            cell.enabled = false;
            return;
        }

        cell.sprite = sprite;
        cell.color = new Color(1f, 1f, 1f, opacity);
        cell.transform.position = node.worldPosition + Vector3.up * yOffset;
        cell.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);

        Vector2 bounds = sprite.bounds.size;
        float targetSize = gridManager.cellSize * cellFill;
        if (bounds.x > 0f && bounds.y > 0f)
        {
            cell.transform.localScale = new Vector3(
                targetSize / bounds.x,
                targetSize / bounds.y,
                1f);
        }
        cell.enabled = true;
    }

    private void HideRange()
    {
        for (int i = 0; i < visibleCells; i++)
            pooledCells[i].enabled = false;
        visibleCells = 0;
    }

    private void HideAll()
    {
        HideRange();
        reachableNodes.Clear();
        if (previewCell != null)
            previewCell.enabled = false;
        shownUnit = null;
        shownOrigin = null;
        shownPlayerId = -1;
        shownMovementPoints = -1;
    }

    private void OnDisable()
    {
        HideAll();
    }

    private static bool IsOverUI()
    {
        return EventSystem.current != null &&
               EventSystem.current.IsPointerOverGameObject();
    }

    private static bool IsOnScreen(Vector2 pointer)
    {
        return pointer.x >= 0f && pointer.y >= 0f &&
               pointer.x < Screen.width && pointer.y < Screen.height;
    }

    private static Vector2 MousePosition()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.position.ReadValue()
            : new Vector2(-1f, -1f);
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.mousePosition;
#else
        return new Vector2(-1f, -1f);
#endif
    }
}
