using UnityEngine;
using System.Collections;
using UnityEngine.EventSystems;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(Camera))]
public class StrategyCameraController : MonoBehaviour
{
    [Header("Referencias")]
    public GridManager gridManager;
    public TurnManager turnManager;
    public AnimalDragController dragController;

    [Header("Movimiento")]
    public float moveSpeed = 8f;
    public float shiftMultiplier = 2.5f;
    public float positionSmoothness = 6f;
    public float edgeMargin = 1f;

    [Header("Arrastre con rueda del raton")]
    [Min(0f)] public float middlePanSensitivity = 1f;
    private bool middleWasHeld;
    private bool middlePanning;
    private Vector2 lastPanMouse;

    [Header("Zoom por niveles")]
    public float[] zoomLevels = { 9f, 13f, 18f, 24f, 30f };
    public int startingZoomIndex = 2;
    public float zoomSmoothness = 7f;

    [Header("Rotacion")]
    public float rotationSensitivity = 0.18f;
    public float rotationSmoothness = 9f;
    public float minPitch = 35f;
    public float maxPitch = 75f;

    [Header("Inicio de partida")]
    [Min(0f)] public float initialCenterDelay = 1f;
    private bool initialFocusCancelled;

    [Header("Camara cinematografica")]
    [Min(0.1f)] public float selectionPositionSmoothness = 2.3f;
    [Min(0.1f)] public float selectionZoomSmoothness = 2.8f;
    public bool focusOnSelection = true;
    public bool followMovingUnit = true;
    public float cinematicZoom = 10f;

    [Header("Seguimiento jugador 2")]
    public bool followAIUnits = true;
    [Min(0.1f)] public float aiPositionSmoothness = 8f;
    [Min(0.1f)] public float aiZoomSmoothness = 7f;
    [Min(0f)] public float aiFocusLeadSeconds = 0.65f;
    private AnimalUnit aiTrackedUnit;

    public bool FocusAIUnit(AnimalUnit unit)
    {
        if (!isActiveAndEnabled || !followAIUnits || unit == null ||
            turnManager == null || turnManager.currentPlayerId != 2 ||
            turnManager.IsGameOver)
            return false;

        PlayerOwnership owner = unit.GetComponent<PlayerOwnership>();
        if (owner == null || owner.playerId != 2)
            return false;

        bool changed = aiTrackedUnit != unit;
        aiTrackedUnit = unit;
        trackedUnit = null;
        initialFocusCancelled = true;
        targetFocus = unit.transform.position;
        return changed;
    }

    private bool IsFollowingAI => followAIUnits && aiTrackedUnit != null &&
        !aiTrackedUnit.IsDead && turnManager != null &&
        turnManager.currentPlayerId == 2 && !turnManager.IsGameOver;

    private Camera cam;
    private Vector3 currentFocus;
    private Vector3 targetFocus;
    private Vector3 previousFocus;

    private float currentDistance;
    private float targetDistance;
    private float previousDistance;

    private float currentYaw;
    private float targetYaw;
    private float currentPitch;
    private float targetPitch;

    private int zoomIndex;
    private int previousPlayer = -1;

    private AnimalUnit trackedUnit;
    private bool ignoreSelectionUntilRelease;

    [Header("Vista tactica cenital")]
    public bool enableTacticalView = true;
    [Min(0.1f)] public float orthographicZoomFactor = 0.75f;

    private bool tacticalViewActive;
    private float previousPerspectiveYaw;
    private float previousPerspectivePitch;

    // Disponible desde Tab o desde el OnClick de un Button.
    public void ToggleTacticalView()
    {
        if (!enableTacticalView || cam == null)
            return;

        tacticalViewActive = !tacticalViewActive;

        if (tacticalViewActive)
        {
            previousPerspectiveYaw = targetYaw;
            previousPerspectivePitch = targetPitch;

            // Si se estaba siguiendo un animal, volver al encuadre anterior.
            if (trackedUnit != null)
            {
                targetFocus = previousFocus;
                trackedUnit = null;
            }

            targetDistance = zoomLevels[zoomIndex];
            targetYaw = 0f;
            targetPitch = 90f;
        }
        else
        {
            targetYaw = previousPerspectiveYaw;
            targetPitch = previousPerspectivePitch;
            targetDistance = zoomLevels[zoomIndex];
        }

        ignoreSelectionUntilRelease = true;
        cam.orthographic = tacticalViewActive;
    }


    private void Start()
    {
        cam = GetComponent<Camera>();
        cam.orthographic = false;

        if (gridManager == null)
            gridManager = FindFirstObjectByType<GridManager>();

        if (turnManager == null)
            turnManager = FindFirstObjectByType<TurnManager>();

        if (dragController == null)
            dragController =
                FindFirstObjectByType<AnimalDragController>();

        if (gridManager == null || gridManager.ground == null)
        {
            Debug.LogError("Falta GridManager en la camara.");
            enabled = false;
            return;
        }

        if (zoomLevels == null || zoomLevels.Length == 0)
            zoomLevels = new float[] { 9f, 13f, 18f, 24f, 30f };

        zoomIndex = Mathf.Clamp(
            startingZoomIndex, 0, zoomLevels.Length - 1);

        currentYaw = targetYaw = transform.eulerAngles.y;
        currentPitch = targetPitch = Mathf.Clamp(
            transform.eulerAngles.x, minPitch, maxPitch);

        currentDistance = targetDistance = zoomLevels[zoomIndex];

        currentFocus = targetFocus =
            gridManager.ground.position;

        // Comenzar en el centro, no directamente sobre las unidades.
        if (turnManager != null)
            previousPlayer = turnManager.currentPlayerId;

        ApplyCameraTransform();
        StartCoroutine(FocusInitialPlayerAfterDelay());
    }

    private IEnumerator FocusInitialPlayerAfterDelay()
    {
        yield return new WaitForSecondsRealtime(initialCenterDelay);

        // Si el jugador ya ha movido la camara, no forzamos el enfoque.
        if (!initialFocusCancelled && turnManager != null && !turnManager.IsGameOver)
            targetFocus = ClampToBoard(GetPlayerFocus(turnManager.currentPlayerId));
    }

    private void LateUpdate()
    {
        if (WasTabPressed())
            ToggleTacticalView();

        CheckTurnChange();

        Vector2 movement = ReadMovement();
        Vector3 mousePan = IsFollowingAI ? Vector3.zero : ReadMiddlePan();
        if (IsFollowingAI)
        {
            middleWasHeld = false;
            middlePanning = false;
        }
        bool keyboardMoving = movement.sqrMagnitude > 0.001f;

        if (!IsFollowingAI && (keyboardMoving || middlePanning))
        {
            initialFocusCancelled = true;
            // Los controles manuales cancelan el seguimiento cinematico.
            trackedUnit = null;
            ignoreSelectionUntilRelease = true;
            targetDistance = zoomLevels[zoomIndex];

            if (keyboardMoving)
            {
                float speed = moveSpeed *
                    (IsShiftPressed() ? shiftMultiplier : 1f);

                Vector3 direction =
                    Quaternion.Euler(0f, targetYaw, 0f) *
                    new Vector3(movement.x, 0f, movement.y);

                targetFocus += direction.normalized *
                    speed * Time.unscaledDeltaTime;
            }

            targetFocus += mousePan;
        }

        if (dragController == null ||
            dragController.SelectedAnimal == null)
        {
            ignoreSelectionUntilRelease = false;
        }

        if (IsFollowingAI)
        {
            targetFocus = aiTrackedUnit.transform.position;
            targetDistance = tacticalViewActive
                ? zoomLevels[zoomIndex] : cinematicZoom;
        }
        else
        {
            aiTrackedUnit = null;
            UpdateUnitFocus();
        }

        float wheel = ReadScroll();

        if (Mathf.Abs(wheel) > 0.01f && trackedUnit == null &&
            (!IsFollowingAI || tacticalViewActive))
        {
            zoomIndex += wheel > 0f ? -1 : 1;
            zoomIndex = Mathf.Clamp(
                zoomIndex, 0, zoomLevels.Length - 1);

            targetDistance = zoomLevels[zoomIndex];
        }

        if (!tacticalViewActive && !middlePanning && IsRightMousePressed() && !IsPointerOverUI())
        {
            Vector2 delta = ReadMouseDelta();

            targetYaw += delta.x * rotationSensitivity;
            targetPitch -= delta.y * rotationSensitivity;
            targetPitch = Mathf.Clamp(
                targetPitch, minPitch, maxPitch);
        }

        targetFocus = ClampToBoard(targetFocus);

        float dt = Time.unscaledDeltaTime;

        // La seleccion tiene una transicion mas lenta que la navegacion normal.
        float focusSpeed = IsFollowingAI ? aiPositionSmoothness : trackedUnit != null
            ? selectionPositionSmoothness : positionSmoothness;
        float focusZoomSpeed = IsFollowingAI ? aiZoomSmoothness : trackedUnit != null
            ? selectionZoomSmoothness : zoomSmoothness;

        float positionT = 1f -
            Mathf.Exp(-focusSpeed * dt);

        float zoomT = 1f -
            Mathf.Exp(-focusZoomSpeed * dt);

        float rotationT = 1f -
            Mathf.Exp(-rotationSmoothness * dt);

        currentFocus = Vector3.Lerp(
            currentFocus, targetFocus, positionT);

        currentDistance = Mathf.Lerp(
            currentDistance, targetDistance, zoomT);

        currentYaw = Mathf.LerpAngle(
            currentYaw, targetYaw, rotationT);

        currentPitch = Mathf.Lerp(
            currentPitch, targetPitch, rotationT);

        if (tacticalViewActive)
        {
            // La rueda conserva los mismos niveles de zoom en ambas vistas.
            float desiredSize = Mathf.Max(1f, currentDistance * orthographicZoomFactor);
            cam.orthographicSize = Mathf.Lerp(cam.orthographicSize, desiredSize, zoomT);
        }

        ApplyCameraTransform();
    }

    private void CheckTurnChange()
    {
        if (turnManager == null ||
            turnManager.currentPlayerId == previousPlayer)
            return;

        previousPlayer = turnManager.currentPlayerId;
        // Preserve a new AI focus if the agent acted before LateUpdate.
        if (previousPlayer != 2) aiTrackedUnit = null;
        initialFocusCancelled = true;
        trackedUnit = null;

        targetFocus = GetPlayerFocus(previousPlayer);

        // Conservar el ultimo nivel elegido manualmente.
        targetDistance = zoomLevels[zoomIndex];
    }

    private void UpdateUnitFocus()
    {
        // El zoom cinematografico no interfiere en la vista tactica.
        if (tacticalViewActive)
            return;

        AnimalUnit selected = dragController != null
            ? dragController.SelectedAnimal
            : null;

        if (selected != null &&
            trackedUnit == null &&
            !ignoreSelectionUntilRelease &&
            focusOnSelection)
        {
            trackedUnit = selected;
            previousFocus = targetFocus;
            previousDistance = targetDistance;

            if (selected.CurrentNode != null)
                targetFocus = selected.CurrentNode.worldPosition;

            targetDistance = cinematicZoom;
        }

        if (trackedUnit == null)
            return;

        // Durante el arrastre no perseguimos al raton.
        if (selected == trackedUnit)
            return;

        if (followMovingUnit && trackedUnit.IsMoving)
        {
            targetFocus = trackedUnit.transform.position;
            return;
        }

        // Al terminar, recuperamos el encuadre anterior.
        targetFocus = previousFocus;
        targetDistance = previousDistance;

        trackedUnit = null;
    }

    private Vector3 GetPlayerFocus(int playerId)
    {
        AnimalUnit[] units =
            FindObjectsByType<AnimalUnit>(
                FindObjectsSortMode.None);

        Vector3 total = Vector3.zero;
        int count = 0;

        foreach (AnimalUnit unit in units)
        {
            if (unit == null || unit.IsDead ||
                unit.CurrentNode == null)
                continue;

            PlayerOwnership owner =
                unit.GetComponent<PlayerOwnership>();

            if (owner == null || owner.playerId != playerId)
                continue;

            total += unit.CurrentNode.worldPosition;
            count++;
        }

        if (count > 0)
            return total / count;

        // Si no tiene unidades, intentamos centrar su base.
        PlayerBase[] bases =
            FindObjectsByType<PlayerBase>(
                FindObjectsSortMode.None);

        foreach (PlayerBase playerBase in bases)
        {
            if (playerBase.playerId == playerId)
                return playerBase.transform.position;
        }

        return gridManager.ground.position;
    }

    private Vector3 ClampToBoard(Vector3 position)
    {
        Vector3 center = gridManager.ground.position;

        float halfWidth = Mathf.Max(
            0f,
            gridManager.width * gridManager.cellSize *
            0.5f - edgeMargin);

        float halfDepth = Mathf.Max(
            0f,
            gridManager.depth * gridManager.cellSize *
            0.5f - edgeMargin);

        position.x = Mathf.Clamp(
            position.x,
            center.x - halfWidth,
            center.x + halfWidth);

        position.z = Mathf.Clamp(
            position.z,
            center.z - halfDepth,
            center.z + halfDepth);

        position.y = center.y;

        return position;
    }

    private void ApplyCameraTransform()
    {
        Quaternion rotation = Quaternion.Euler(
            currentPitch, currentYaw, 0f);

        transform.rotation = rotation;
        transform.position = currentFocus -
            rotation * Vector3.forward * currentDistance;
    }

    private Vector3 ReadMiddlePan()
    {
        bool held = IsMiddleMousePressed();
        Vector2 mouse = ReadMousePosition();

        if (!held)
        {
            middleWasHeld = false;
            middlePanning = false;
            return Vector3.zero;
        }

        if (!middleWasHeld)
        {
            middleWasHeld = true;
            middlePanning = !IsPointerOverUI();
            lastPanMouse = mouse;

            if (middlePanning)
                targetFocus = currentFocus;

            return Vector3.zero;
        }

        if (!middlePanning)
            return Vector3.zero;

        Plane plane = new Plane(Vector3.up,
            gridManager.ground.position);

        Ray previousRay = cam.ScreenPointToRay(lastPanMouse);
        Ray currentRay = cam.ScreenPointToRay(mouse);
        lastPanMouse = mouse;

        if (plane.Raycast(previousRay, out float previousHit) &&
            plane.Raycast(currentRay, out float currentHit))
        {
            Vector3 delta = previousRay.GetPoint(previousHit) -
                currentRay.GetPoint(currentHit);
            delta.y = 0f;
            return delta * middlePanSensitivity;
        }

        return Vector3.zero;
    }

    private static bool WasTabPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.Tab);
#else
        return false;
#endif
    }

    private static bool IsMiddleMousePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null &&
            Mouse.current.middleButton.isPressed;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButton(2);
#else
        return false;
#endif
    }

    private static Vector2 ReadMousePosition()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null
            ? Mouse.current.position.ReadValue()
            : Vector2.zero;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.mousePosition;
#else
        return Vector2.zero;
#endif
    }

    private static bool IsPointerOverUI()
    {
        return EventSystem.current != null &&
            EventSystem.current.IsPointerOverGameObject();
    }

    private static Vector2 ReadMovement()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current == null)
            return Vector2.zero;

        float x = 0f;
        float y = 0f;

        if (Keyboard.current.aKey.isPressed) x--;
        if (Keyboard.current.dKey.isPressed) x++;
        if (Keyboard.current.sKey.isPressed) y--;
        if (Keyboard.current.wKey.isPressed) y++;

        return new Vector2(x, y);
#elif ENABLE_LEGACY_INPUT_MANAGER
        return new Vector2(
            Input.GetAxisRaw("Horizontal"),
            Input.GetAxisRaw("Vertical"));
#else
        return Vector2.zero;
#endif
    }

    private static bool IsShiftPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null &&
            (Keyboard.current.leftShiftKey.isPressed ||
             Keyboard.current.rightShiftKey.isPressed);
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKey(KeyCode.LeftShift) ||
            Input.GetKey(KeyCode.RightShift);
#else
        return false;
#endif
    }

    private static float ReadScroll()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null
            ? Mouse.current.scroll.ReadValue().y
            : 0f;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetAxisRaw("Mouse ScrollWheel");
#else
        return 0f;
#endif
    }

    private static bool IsRightMousePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null &&
            Mouse.current.rightButton.isPressed;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButton(1);
#else
        return false;
#endif
    }

    private static Vector2 ReadMouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null
            ? Mouse.current.delta.ReadValue()
            : Vector2.zero;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return new Vector2(
            Input.GetAxis("Mouse X") * 12f,
            Input.GetAxis("Mouse Y") * 12f);
#else
        return Vector2.zero;
#endif
    }
}
