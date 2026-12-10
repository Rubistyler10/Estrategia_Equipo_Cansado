using UnityEngine;
using UnityEngine.UI;

public class BaseHealthUI : MonoBehaviour
{
    [Header("Bases de los jugadores")]
    [SerializeField] private PlayerBase baseJugador1;
    [SerializeField] private PlayerBase baseJugador2;

    [Header("Barras de vida")]
    [SerializeField] private Image barraVidaJ1;
    [SerializeField] private Image barraVidaJ2;

    [Header("Contenedores")]
    [SerializeField] private RectTransform contenedorJ1;
    [SerializeField] private RectTransform contenedorJ2;

    [Header("Posicionamiento")]
    [SerializeField] private Camera camaraJuego;
    [SerializeField] private Canvas canvas;
    [SerializeField] private float altura = 1.5f;
    [SerializeField] private Vector2 offsetPantalla =
        new Vector2(0f, 35f);

    private void Start()
    {
        if (camaraJuego == null)
            camaraJuego = Camera.main;

        if (canvas == null)
            canvas = GetComponentInParent<Canvas>();
    }

    private void LateUpdate()
    {
        ActualizarBarra(
            baseJugador1, barraVidaJ1, contenedorJ1);

        ActualizarBarra(
            baseJugador2, barraVidaJ2, contenedorJ2);
    }

    private void ActualizarBarra(
        PlayerBase playerBase,
        Image barra,
        RectTransform contenedor)
    {
        if (barra == null || contenedor == null)
            return;

        if (playerBase == null || playerBase.IsDestroyed)
        {
            barra.fillAmount = 0f;
            contenedor.gameObject.SetActive(false);
            return;
        }

        barra.fillAmount = Mathf.Clamp01(
            (float)playerBase.CurrentHealth /
            Mathf.Max(1, playerBase.maxHealth)
        );

        if (camaraJuego == null || canvas == null)
            return;

        Vector3 posicionMundo =
            playerBase.transform.position +
            Vector3.up * altura;

        Vector3 posicionPantalla =
            camaraJuego.WorldToScreenPoint(posicionMundo);

        bool visible =
            posicionPantalla.z > 0 &&
            posicionPantalla.x >= 0 &&
            posicionPantalla.x <= camaraJuego.pixelWidth &&
            posicionPantalla.y >= 0 &&
            posicionPantalla.y <= camaraJuego.pixelHeight;

        contenedor.gameObject.SetActive(visible);

        if (!visible)
            return;

        RectTransform padre =
            contenedor.parent as RectTransform;

        if (padre == null)
            return;

        Camera camaraUI =
            canvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null
            : canvas.worldCamera;

        Vector2 puntoPantalla =
            (Vector2)posicionPantalla + offsetPantalla;

        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
            padre,
            puntoPantalla,
            camaraUI,
            out Vector2 posicionLocal))
        {
            contenedor.localPosition = new Vector3(
                posicionLocal.x,
                posicionLocal.y,
                0f
            );
        }
    }
}
